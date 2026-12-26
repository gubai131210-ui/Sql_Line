"""首推比例实验。仅写 local 内的离线记录，禁止将估计值计成已执行结果。"""
import argparse
import hashlib
import json
import platform
from importlib.metadata import version
from itertools import chain

import numpy as np
import pandas as pd
from scipy.special import expit, logit
from threadpoolctl import threadpool_limits

from dose_choice import audit_selection
from dose_diagnostics import conditional_shift, directional_comparisons, drift, pair_deltas, position_gaps
from dose_features import state_features, supported_set
from dose_guard import EVIDENCE, add_scores, controls, rank_options
from dose_metrics import compare, diagnostics, mark_supported, order, stratified_bootstrap, summarize
from dose_models import compare_models
from dose_recent import RECENT_COLUMNS, RecentTransfer, benefit_filter, recent_filter, recent_policy
from dose_sensitivity import ForwardMatches, simulated_effects
from dose_support import SupportIndex
from evaluate import FOLDS, output_dir, windows
from features import features
from models import delayed_offsets
from response import diameters
from samples import MOVES, build_samples
from source import HERE, POINTS, load_records


def first_week(a, month):
    start = pd.Timestamp(month+"-01")
    cutoff = start-pd.Timedelta(days=7)
    return {"train": a.end < cutoff,
            "cal": (a.time >= cutoff) & (a.end < start),
            "check": (a.time >= start) & (a.end < start+pd.Timedelta(days=7))}


def forecast_scores(observed, batch, month, part):
    """原动作的实测质量只用于检查风险识别，不能评价未执行动作。"""
    subset = batch.loc[batch.df.between(26, 50)]
    for group, flag in [("all", np.ones(len(subset), bool)), ("recent", observed["available"])]:
        y = subset.y.to_numpy()[flag]
        if not len(y):
            continue
        for method, probs in observed.items():
            if method == "available":
                continue
            p = probs[flag]
            yield dict(month=month, part=part, group=group, model=method, n=len(y), passed=int(y.sum()),
                       brier=np.mean((p-y)**2), actual=y.mean(), avg_score=p.mean())


def score_original(observed, a, state, split, name, model):
    mid = a.df.between(26, 50)
    if name not in {"V1_ExtraTrees", "V1_LightGBM", "MidBoost", "Transfer", "RecentTransfer"}:
        return
    if name == "V1_LightGBM":
        active = a.loc[np.logical_or.reduce([split[p].to_numpy() for p in observed])]
        raw = model.score(state.loc[active.index], active.ratio.to_numpy(), active.value.to_numpy())
        prob = pd.Series(raw, index=active.index).clip(1e-5, 1-1e-5)
        adjusted = expit(logit(prob)+delayed_offsets(active, prob).reindex(active.index))
    for part, forecasts in observed.items():
        b = a.loc[split[part] & mid]
        forecasts[name] = model.score(state.loc[b.index], b.ratio.to_numpy(), b.value.to_numpy())
        if name == "V1_LightGBM":
            forecasts["V1_R2R"] = adjusted.loc[b.index].to_numpy()
        if name == "RecentTransfer":
            available = model.coverage(b.index)
            forecasts["available"] = available
            combo = .5*forecasts[name] + .5*forecasts["V1_R2R"]
            forecasts["Blend"] = np.where(available, combo, forecasts["V1_R2R"])


def compare_folds(a, x, state, split, parts, options, month, recent):
    mid = a.df.between(26, 50)
    pairs = {p: compare(a.loc[split[p] & mid], state) for p in parts}
    methods = ["large"]
    training = []
    observed = {p: {} for p in parts}
    recent.attach(options)
    models = compare_models(a, x, state, split)
    for name, model in chain(models, [("RecentTransfer", recent)]):
        for g in pairs.values():
            g[name] = order(model, a, state, g)
        score_original(observed, a, state, split, name, model)
        add_scores(name, model, state, options)
        methods.append(name)
        if name == "PairedLogit":
            training.append(dict(month=month, part=parts[-1], pairs=model.n_pairs,
                                 train=int(split["train"].sum()), cal=int(split["cal"].sum())))
        if name == "Transfer":
            training[-1].update(response_pairs=model.n_pairs, slope=model.slope)
    for g in pairs.values():
        mark_supported(g, options)
        g["Vote"] = np.sign(g.LocalTilt + g.ShapeResponse + g.V1_ExtraTrees)
    return pairs, methods + ["Vote"], training, observed


def noise_table(batch, month):
    """近时同指令复现性。两颗不同产品包含材料及形状差异，不能解释为仪器重复精度。"""
    b = batch[batch.df.between(26, 50)].copy()
    key = ["factory", "pos", "df", "value"]
    b["idx"] = b.groupby(key).cumcount()
    b["pair"] = b.idx // 2
    p = b[b.idx % 2 == 0].merge(b[b.idx % 2 == 1], on=key+["pair"])
    p = p[p.time_y-p.time_x <= pd.Timedelta(days=1)]
    delta = (p.residual_y-p.residual_x).abs()
    return dict(month=month, pairs=len(p), discordant=int((p.y_x != p.y_y).sum()),
                median_abs=delta.median()/100, p90_abs=delta.quantile(.9)/100)


def actual_diameters(batch, state):
    # 将推点起始的六条带符号直径恢复为 1↔7 到 6↔12 的固定顺序。
    post = diameters(state.loc[batch.index]) + batch[MOVES].to_numpy()
    order = (np.arange(6) - (batch.pos.to_numpy(int)[:, None]-1)) % 6
    return np.abs(np.take_along_axis(post, order, axis=1))/100


def choice_records(options):
    ranked = rank_options(options, context=True)
    out = ranked[EVIDENCE + RECENT_COLUMNS].copy()
    out["recent_ok"] = recent_filter(ranked)
    out["benefit_ok"] = benefit_filter(ranked)
    out.insert(0, "case_no", ranked.row + 1)
    out["alt"] /= 100
    return out


def audit_policies(db, policy, batch, state, month, part):
    pairs = compare(batch, state)
    forward = ForwardMatches(batch, state)
    for name, decision in policy.items():
        db["policy"].extend(dict(part=part, method=name, **r) for r in
                            audit_selection(decision, batch, pairs, month))
        db["forward"].extend(dict(month=month, part=part, method=name, **r) for r in
                             forward.with_controls(decision))
    db["sensitivity"].extend(simulated_effects(batch, state, policy, month, part))


def append_decisions(db, batch, options, state, month, part):
    policy = dict(controls(batch, options))
    policy["recent"] = recent_policy(batch, options)
    policy["benefit"] = recent_policy(batch, options, benefit=True)
    agree = policy["context"].chosen_value == policy["recent"].chosen_value
    consensus = policy["retain"].copy()
    fields = ["chosen_value", "chosen_ratio", "changed"]
    consensus.loc[agree, fields] = policy["context"].loc[agree, fields]
    policy["agree"] = consensus
    audit_policies(db, policy, batch, state, month, part)
    choices = policy["context"].copy()
    choices["recent_ratio"] = policy["recent"].chosen_ratio / 100
    choices["benefit_ratio"] = policy["benefit"].chosen_ratio / 100
    choices["explore_ratio"] = policy["gate70"].chosen_ratio / 100
    if not options.empty:
        db["options"].append(choice_records(options))
    for name, decision in policy.items():
        choices[name] = decision.chosen_value
    # 全部计算完成以后才合入原比例的真实标签。
    choices["observed_at_original"] = batch.y
    choices["actual_outcome"] = batch.outcome
    choices["case_no"] = choices.index + 1
    choices["month"], choices["part"] = month, part
    choices["measured"] = batch.time
    choices[POINTS] = batch[POINTS]/100
    choices[[f"post_df{k+1}" for k in range(6)]] = actual_diameters(batch, state)
    for k in ["df", "ratio", "chosen_ratio", "alt"]:
        if k in choices:
            choices[k] = choices[k]/100
    db["decisions"].append(choices)


def fold(db, a, x, state, support, recent, month, check):
    split = first_week(a, month) if check else windows(a, month)
    parts = ["check"] if check else ["valid", "test"]
    key = parts[-1]
    active = np.logical_or.reduce([split[p].to_numpy() for p in parts])
    opts = supported_set(a, active & (a.df <= 60))
    support.attach(opts)
    pairs, methods, info, observed = compare_folds(a, x, state, split, parts, opts, month, recent)
    db["training"].extend(info)
    for part, p in pairs.items():
        batch = a.loc[split[part]]
        db["forecast"].extend(forecast_scores(observed[part], batch, month, part))
        db["ranking"].extend(summarize(p, methods, month, part))
        db[part].append(p)
        db["noise"].append(dict(part=part, **noise_table(batch, month)))
        db["paired_effect"].extend(directional_comparisons(a, state, p, month, part))
        these = opts[opts.row.isin(batch.index)]
        append_decisions(db, batch, these, state, month, part)
        print(month, part, "products", len(batch), "pairs", len(p),
              "alternative actions", len(these), flush=True)
    return methods


def write_table(table, path, digits=8):
    # 并行树的末位舍入可能产生负零。只在输出副本中规范化，不改变决策。
    for field in table.select_dtypes(include="floating"):
        tiny = table[field].abs() < .5 * 10**-digits
        if tiny.any():
            table.loc[tiny, field] = 0.
    table.to_csv(path, index=False, float_format=f"%.{digits}f")


def save(db, audit, names, folder):
    folder.mkdir(parents=True, exist_ok=True)
    for part in ["test", "check", "valid"]:
        pairs = pd.concat(db.pop(part), ignore_index=True)
        db["uncertainty"].extend(dict(part=part, **r) for r in
                                 stratified_bootstrap(pairs, names))
    decisions = pd.concat(db.pop("decisions"), ignore_index=True)
    if decisions.case_no.duplicated().any():
        raise ValueError("测试窗口重叠")
    write_table(decisions, folder/"decisions.csv", 6)
    candidates = db.pop("options")
    opts = pd.concat(candidates, ignore_index=True) if candidates else pd.DataFrame(
        columns=["case_no", *EVIDENCE, *RECENT_COLUMNS, "recent_ok", "benefit_ok"])
    write_table(opts.sort_values("case_no", kind="stable"), folder/"options.csv")
    for name, rows in db.items():
        write_table(pd.DataFrame(rows), folder/f"{name}.csv")
    (folder/"snapshot.json").write_text(json.dumps(audit, indent=2)+"\n", encoding="utf-8")


def run_folder(name):
    folder = output_dir(name)
    if folder.parent != HERE/"local" or (folder/"splits.csv").exists():
        raise ValueError("请为第二阶段选独立结果目录")
    return folder


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", default="dose")
    parser.add_argument("--max-id", type=int)
    args = parser.parse_args()
    folder = run_folder(args.out)
    if (folder/"cycle_snapshot.json").exists():
        parser.error("请和多推研究使用不同的结果目录")
    high, rows = load_records(args.max_id)
    a, counts = build_samples(rows)
    del rows
    x, _ = features(a)
    state = state_features(a, x)
    support = SupportIndex(a, state)
    recent = RecentTransfer(a, state)
    sig = pd.util.hash_pandas_object(a, index=False).to_numpy().tobytes()
    deps = ["numpy", "pandas", "scikit-learn", "scipy", "lightgbm", "catboost", "pyodbc"]
    audit = dict(max_id=high, counts=counts, data_sha256=hashlib.sha256(sig).hexdigest(),
                 python=platform.python_version(), versions={k: version(k) for k in deps},
                 folds=FOLDS, first=str(a.time.min()),
                 middle=int(a.df.between(26, 50).sum()), last=str(a.end.max()))
    print(audit, flush=True)
    db = {n: [] for n in ["test", "check", "valid", "uncertainty", "diagnostics", "training",
                           "decisions", "options", "policy", "ranking", "noise", "paired_effect",
                           "forecast", "forward", "sensitivity"]}
    db["position_gaps"] = list(position_gaps(a))
    db["drift"] = list(drift(a, state))
    db["common_cells"] = list(conditional_shift(a, state))
    db["paired_steps"] = list(pair_deltas(a, state))
    for month in sorted(a.time.dt.to_period("M").unique()):
        db["diagnostics"].extend(diagnostics(a, state, month))
    with threadpool_limits(limits=1):
        for check in [False, True]:
            for month in FOLDS:
                names = fold(db, a, x, state, support, recent, month, check)
    save(db, audit, names, folder)


if __name__ == "__main__":
    main()
