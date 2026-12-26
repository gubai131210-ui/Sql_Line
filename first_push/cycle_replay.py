"""读取 SQL Server 完整测量时序，比较五推上限内的实际轨迹与候选规则。"""
import argparse
import hashlib
import json
import platform

import numpy as np
import pandas as pd
from threadpoolctl import threadpool_limits

from cycle_metrics import (feedback_type, forecast, ordering, pair_table, policy_stats, score_policy,
                           summarize_steps)
from cycle_models import Models, decide
from cycle_rules import Bank, current
from cycle_samples import MAX_PUSH, case_table, focus, main_rows, make_cycles, summarize_cases
from cycle_sim import simulate
from cycle_window import LIVE, WINDOWS, add_windows
from dose_replay import run_folder, write_table
from evaluate import FOLDS
from samples import build_samples, command
from source import load_records


def cutoff(month, part):
    return pd.Timestamp(month+"-01")+pd.Timedelta(days={"test": 14, "valid": 7, "check": 0}[part])


def history_before(a, start):
    use = a.clean & (a.end < start) & (a.end >= start-pd.Timedelta(days=60))
    return a.loc[use].copy()


def attach_first(a, rows, high, name):
    """只读取前一阶段的初测动作和事前选值，禁止以原实绩选择分支。"""
    folder = run_folder(name)
    meta = json.loads((folder/"snapshot.json").read_text(encoding="utf-8"))
    initial, _ = build_samples(rows)
    sig = pd.util.hash_pandas_object(initial, index=False).to_numpy().tobytes()
    if meta["max_id"] != high or hashlib.sha256(sig).hexdigest() != meta["data_sha256"]:
        raise ValueError("首推与完整轨迹不是同一快照")
    cols = ["case_no", "value", "chosen_value", "chosen_ratio", "agree", "benefit",
            "recent_ratio", "benefit_ratio", "recent"]
    first = pd.read_csv(folder/"decisions.csv", usecols=cols).set_index("case_no", verify_integrity=True)
    start = a[focus(a) & a.part.isin(["test", "valid", "check"]) & (a.step == 1)]
    mapped = first.reindex(start.case_no)
    if mapped.isna().any().any():
        raise ValueError("首推记录缺少结果，无法组合")
    ratio = np.rint(mapped.chosen_ratio.to_numpy()*100).astype(int)
    if not np.array_equal(start.value, mapped.value) or not np.array_equal(
            command(start.df.to_numpy(), ratio), mapped.chosen_value):
        raise ValueError("首推样本号或候选指令不符")
    priority = (mapped.chosen_value == mapped.agree) & (mapped.agree == mapped.benefit)
    a.loc[start.index, "strict_ratio"] = ratio
    a.loc[start.index, "priority_ratio"] = np.where(priority, ratio, start.ratio.to_numpy())
    for method in ("recent", "benefit"):
        field = method+"_ratio"
        candidate = np.rint(mapped[field].to_numpy()*100).astype(int)
        if not np.array_equal(command(start.df.to_numpy(), candidate), mapped[method]):
            raise ValueError("首推比例与指令不匹配")
        a.loc[start.index, field] = candidate


def replay_part(db, steps, month, part, repeats):
    start = cutoff(month, part)
    raw = steps[focus(steps) & (steps.month == month) & (steps.part == part)]
    a = raw[raw.clean].reset_index(drop=True)
    if a.empty:
        return
    bank = Bank(history_before(steps, start))
    models = Models(bank)
    opts, selected, scores = decide(bank, models, current(a), a.ratio.to_numpy(int))
    pairs = pair_table(bank, models, a, opts, scores)
    alternative = score_policy(a, opts, selected)
    for key, items in [("ranking", ordering(pairs)), ("forecast", forecast(a, opts, scores)),
                       ("policy", policy_stats(a, alternative, pairs))]:
        db[key].extend(dict(month=month, part=part, **row) for row in items)
    db["pairs"].append(pairs.drop(columns=["i","j"]).assign(month=month, part=part))
    db["shadow"].append(alternative.assign(month=month, part=part))
    print(month, part, "clean", len(a), "options", len(opts.row)-len(a), "pairs", len(pairs), flush=True)
    if part == "test" and repeats:
        for row in simulate(raw, bank, models, repeats, daily=db["daily"]):
            db["simulation"].append(dict(month=month, **row))
            if row["method"] == "original":
                print("simulation", month, row["engine"], "products", row["products"], flush=True)


def save_observations(folder, a, cases):
    write_table(pd.DataFrame(summarize_cases(cases)), folder/"observed.csv")
    main = a[main_rows(a)].copy()
    main["response"] = feedback_type(main)
    write_table(pd.DataFrame(summarize_steps(main)), folder/"responses.csv")
    columns = ["case_no", "month", "part", "time", "step", "factory", "initial", "pos",
               "df", "ratio", "value", "direction", "prev_gain", "gap", "delayed", "known",
               "clean", "point_ok", "action_ok", "outcome", "post", "residual"]
    trace = a.loc[focus(a), columns].copy()
    sizes = ["initial", "df", "ratio", "post", "residual"]
    trace[sizes] = trace[sizes]/100
    trace.loc[~trace.known, ["post", "residual"]] = np.nan
    write_table(trace, folder/"trace.csv")
    cases = cases.reset_index()
    cases["initial"] /= 100
    write_table(cases, folder/"products.csv")
    initial = a[a.live_options.notna()].copy()
    columns = ["case_no", "month", "part", "time", "factory", "pos", "df", "ratio", "value",
               "live_options", "clean", "y", "outcome", *[k+"_n" for k in WINDOWS]]
    columns += [k+"_ratio" for k in LIVE + ["strict", "priority", "recent", "benefit"]
                if k+"_ratio" in initial]
    scale = [key for key in columns if key in ("df", "ratio") or key.endswith("_ratio")]
    initial[scale] = initial[scale]/100
    write_table(initial[columns], folder/"first_actions.csv")


def record_run(a, counts, high, db, folder):
    digest = pd.util.hash_pandas_object(a, index=False).to_numpy().tobytes()
    audit = dict(max_id=high, counts=counts, first=str(a.time.min()), last=str(a.end.max()),
                 max_push=MAX_PUSH, python=platform.python_version(),
                 data_sha256=hashlib.sha256(digest).hexdigest())
    folder.mkdir(parents=True, exist_ok=True)
    save_observations(folder, a, case_table(a))
    for key, rows in db.items():
        table = pd.concat(rows, ignore_index=True) if key in {"pairs","shadow"} else pd.DataFrame(rows)
        write_table(table, folder/(key+".csv"))
    (folder/"cycle_snapshot.json").write_text(json.dumps(audit, indent=2)+"\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--max-id", type=int)
    parser.add_argument("--out", default="cycles")
    parser.add_argument("--repeats", type=int, default=3)
    parser.add_argument("--first-source", help="同一快照的首推实验目录名，启用组合策略")
    args = parser.parse_args()
    folder = run_folder(args.out)
    if (folder/"snapshot.json").exists():
        parser.error("请和首推研究使用不同的结果目录")
    if args.repeats < 0:
        parser.error("模拟次数不能为负")
    high, rows = load_records(args.max_id, full_trace=True)
    a, counts = make_cycles(rows)
    if args.first_source:
        attach_first(a, rows, high, args.first_source)
    del rows
    print("snapshot", high, "steps", len(a), "products", counts["eligible"], flush=True)
    add_windows(a)
    db = {k: [] for k in ["policy","pairs","ranking","forecast","shadow","simulation","daily"]}
    with threadpool_limits(limits=1):
        for part in ["test", "valid", "check"]:
            for month in FOLDS:
                replay_part(db, a, month, part, args.repeats)
    record_run(a, counts, high, db, folder)


if __name__ == "__main__":
    main()
