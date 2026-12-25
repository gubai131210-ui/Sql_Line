"""一次只读提取，按时间滚动验证。本地输出汇总和无 SN 的候选明细。"""
import argparse
import hashlib
import json
import platform
from importlib.metadata import version
from pathlib import Path

import numpy as np
import pandas as pd
from sklearn.metrics import brier_score_loss, log_loss, roc_auc_score
from threadpoolctl import threadpool_limits

from features import features
from models import Predictor, algorithms, delayed_offsets
from policy import candidate_scores, consensus, matched_pairs, pair_metrics, supported_options
from samples import build_samples
from source import HERE, load_records

FOLDS = ("2026-10", "2026-11", "2026-12")
FULL = ["Logistic", "ExtraTrees", "MLP", "LightGBM", "LightGBM_R2R", "CatBoost", "ResponseKNN"]


def windows(a, month):
    start = pd.Timestamp(month + "-01")
    cut1, cut2 = start + pd.Timedelta(days=7), start + pd.Timedelta(days=14)
    stop = start + pd.offsets.MonthBegin()
    return {
        "train": a.end < start,
        "cal": (a.time >= start) & (a.end < cut1),
        "valid": (a.time >= cut1) & (a.end < cut2),
        "test": (a.time >= cut2) & (a.end < stop),
    }


def metrics(y, p):
    return {"n": len(y), "pass_n": int(y.sum()), "pass_rate": y.mean(),
            "avg_prob": p.mean(), "brier": brier_score_loss(y, p),
            "logloss": log_loss(y, p, labels=[0, 1]),
            "auc": roc_auc_score(y, p) if y.nunique() == 2 else None}


def by_segment(a, p, month, name):
    b = a.copy()
    b["band"] = pd.cut(b.df, [16, 25, 50, 60, np.inf],
                       labels=["17-25", "26-50", "51-60", "61+"])
    b["day"] = b.time.dt.strftime("%Y-%m-%d")
    b["prob_bin"] = pd.cut(p, np.linspace(0, 1, 11), include_lowest=True)
    for field in ["band", "pos", "factory", "day", "prob_bin"]:
        for key, g in b.groupby(field, observed=True):
            yield {"month": month, "model": name, "field": field, "key": str(key),
                   **metrics(g.y, p.loc[g.index])}


def evaluate_one(model, x, a, split, pairs, name, month):
    model.fit(x, a, split["train"], split["cal"])
    if name == "LightGBM_R2R":
        rows = a.loc[split["valid"] | split["test"]]
        probs = pd.Series(model.predict(x.loc[rows.index]), index=rows.index)
        model.offsets = delayed_offsets(rows, probs)
    results = []
    for part in ["valid", "test"]:
        block = a.loc[split[part]]
        p = pd.Series(model.predict(x.loc[block.index]), index=block.index)
        stats = metrics(block.y, p)
        ranking = pair_metrics(model, x, a, pairs[part])
        results.append(dict(month=month, model=name, part=part,
                            epoch=getattr(model.model, "epoch", None), **stats, **ranking))
        print(month, name, part, "Brier=%.5f AUC=%.4f" % (stats["brier"], stats["auc"]),
              flush=True)
    return results, p


def run_fold(a, x, static, month, tables):
    split = windows(a, month)
    block = a.loc[split["test"]]
    start = pd.Timestamp(month + "-15")
    pairs = {k: matched_pairs(a.loc[split[k]]) for k in ["valid", "test"]}
    opts = supported_options(a, start, split["test"])
    scores, validation, predictions = {}, {}, {}
    tables["splits"].append(dict(month=month, **{k: int(m.sum()) for k, m in split.items()}))
    for name, cols, estimator in algorithms(static, list(x.columns)):
        model = Predictor(cols, estimator)
        rows, p = evaluate_one(model, x, a, split, pairs, name, month)
        tables["metrics"].extend(rows)
        tables["segments"].extend(by_segment(block, p, month, name))
        predictions[name] = p
        if name in FULL:
            validation[name] = rows[0]["brier"]
            scores[name] = candidate_scores(model, x, opts, p)
    chosen = min(validation, key=validation.get)
    proposal, cases = consensus(opts, pd.DataFrame(scores), chosen, block, predictions[chosen],
                                pairs["test"])
    tables["offline_cases"].extend(cases.assign(month=month).to_dict("records"))
    tables["policy"].append(dict(month=month, chosen=chosen, **proposal))
    tables["uncertainty"].extend(day_bootstrap(block, predictions, month, chosen))


def day_bootstrap(block, predictions, month, chosen):
    # 按生产日重抽，保留同日测量的相关性；仅反映本窗口内的不确定性。
    losses = pd.DataFrame(predictions).sub(block.y, axis=0).pow(2)
    grouped = losses.groupby(block.time.dt.normalize())
    totals = grouped.sum()
    n = grouped.size().to_numpy()
    draws = np.random.default_rng(113).integers(len(n), size=(2000, len(n)))
    for name in totals:
        diff = (totals[chosen] - totals[name]).to_numpy()
        boot = diff[draws].sum(axis=1) / n[draws].sum(axis=1)
        low, high = np.quantile(boot, [0.025, 0.975])
        yield dict(month=month, chosen=chosen, versus=name,
                   delta=diff.sum()/len(block), low=low, high=high)


def save(out, a, tables, audit):
    out.mkdir(parents=True, exist_ok=True)
    for name, rows in tables.items():
        pd.DataFrame(rows).to_csv(out / f"{name}.csv", index=False, float_format="%.7f")
    outcome = pd.crosstab(a.time.dt.strftime("%Y-%m"), a.outcome)
    outcome.to_csv(out / "outcomes.csv")
    (out / "snapshot.json").write_text(
        json.dumps(audit, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def output_dir(folder):
    private = (HERE / "local").resolve()
    destination = (private / folder).resolve()
    if not destination.is_relative_to(private) or private.parent != HERE or private.name != "local":
        raise ValueError("结果只能保存在 first_push/local 下")
    return destination


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--max-id", type=int, help="限定历史快照，默认读取当前最大 ID")
    parser.add_argument("--out", type=Path, default=Path("latest"), help="local 下的子目录")
    args = parser.parse_args()
    out = output_dir(args.out)
    high, rows = load_records(args.max_id)
    a, counts = build_samples(rows)
    print("max_id", high, counts, flush=True)
    x, static = features(a)
    signature = pd.util.hash_pandas_object(a, index=False).to_numpy().tobytes()
    packages = ["numpy", "pandas", "pyodbc", "scikit-learn", "scipy", "catboost", "lightgbm"]
    audit = dict(max_id=high, first_two_rows=len(rows), last_eligible=str(a.end.max()),
                 counts=counts, data_sha256=hashlib.sha256(signature).hexdigest(),
                 python=platform.python_version(), packages={p: version(p) for p in packages})
    tables = {k: [] for k in ("metrics", "segments", "splits", "policy", "uncertainty",
                             "offline_cases")}
    with threadpool_limits(limits=1):
        for month in FOLDS:
            run_fold(a, x, static, month, tables)
    save(out, a, tables, audit)
    print(tables["policy"])


if __name__ == "__main__":
    main()
