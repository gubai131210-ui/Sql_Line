"""观察性检查。预测分差不是实际改参效果，不做任何写入或设备操作。"""
from collections import defaultdict

import numpy as np
import pandas as pd

from features import with_action
from samples import command

GROUP = ["factory", "pos", "bin"]
MIN_ROWS = 10
MIN_DAYS = 2
MIN_MARGIN = 0.05


def supported_options(a, start, evaluation):
    # 在评估窗口开始前冻结候选集，限制在同厂、同点、相近 DF 内已多日使用的比例。
    before = a.loc[(a.end < start) & (a.time >= start - pd.Timedelta(days=60))].copy()
    before["bin"] = (before.df - 16) // 5
    before["date"] = before.time.dt.normalize()
    group = before.groupby(GROUP + ["ratio"]).date.agg(["size", "nunique"])
    support = group[(group["size"] >= MIN_ROWS) & (group["nunique"] >= MIN_DAYS)]
    products = a.loc[evaluation, ["factory", "pos", "df", "ratio", "value"]].copy()
    products["bin"] = (products.df - 16) // 5
    products["row"] = products.index
    options = products.merge(support.reset_index(), on=GROUP, suffixes=("", "_alt"))
    known = options.loc[options.ratio == options.ratio_alt, "row"]
    options = options[options.row.isin(known)].copy()
    options["new_value"] = command(options.df, options.ratio_alt)
    diff = (options.new_value - options.value).abs()
    options = options[(diff > 0) & (diff <= options.value * 0.15)]
    return options.drop_duplicates(["row", "new_value"]).reset_index(drop=True)


def matched_pairs(block):
    # 同点、同 DF、同厂，24 小时内挑时间最近的异比例记录。一对仅使用一次，配对不看结果。
    groups = defaultdict(list)
    pairs = []
    for i, row in block.iterrows():
        key = (row.factory, row.pos, row.df)
        pool = groups[key]
        while pool and row.time - block.at[pool[0], "time"] > pd.Timedelta(days=1):
            pool.pop(0)
        earlier = next((j for j in reversed(pool) if block.at[j, "value"] != row.value), None)
        if earlier is None:
            pool.append(i)
        else:
            pairs.append((earlier, i))
            pool.remove(earlier)
    return np.asarray(pairs, dtype=int).reshape(-1, 2)


def pair_metrics(model, x, a, pairs):
    # 使用前一颗当时可用的特征给两个指令打分，避免后一颗的历史特征包含前一颗结果。
    i, j = pairs.T
    different = a.y.loc[i].to_numpy() != a.y.loc[j].to_numpy()
    i, j = i[different], j[different]
    result = {"pairs": len(pairs), "discordant": len(i), "rank_score": None,
              "near_n": 0, "near_score": None, "mid_n": 0, "mid_score": None}
    if not len(i):
        return result
    context = x.loc[i]
    alt = with_action(context, a.ratio.loc[j].to_numpy())
    delta = model.predict(context) - model.predict(alt)
    correct = delta * (2 * a.y.loc[i].to_numpy() - 1)
    points = np.where(abs(correct) < 1e-8, 0.5, correct > 0)
    result["rank_score"] = points.mean()
    near = abs(alt.value - context.value) <= context.value * 0.15
    mid = context.df.between(26, 50)
    for key, mask in [("near", near), ("mid", mid), ("mid_near", near & mid),
                      ("small", context.df <= 25)]:
        result[key + "_n"] = int(mask.sum())
        if mask.any():
            result[key + "_score"] = points[mask].mean()
            winner_is_larger = (context.value > alt.value).to_numpy() == a.y.loc[i].to_numpy()
            result[key + "_larger"] = winner_is_larger[mask].mean()
    return result


def candidate_scores(model, x, options, logged):
    if options.empty:
        return np.array([], dtype=float)
    hypothetical = with_action(x.loc[options.row], options.ratio_alt.to_numpy())
    return model.predict(hypothetical) - logged.loc[options.row].to_numpy()


def overlap(best, block, pairs):
    # 仅统计前一颗的候选值正好在后一颗被执行的配对。后一颗是不同产品。
    used = best.set_index("row").new_value.to_dict()
    matched = [(i, j) for i, j in pairs if used.get(i) == block.at[j, "value"]]
    change = [int(block.at[j, "y"]) - int(block.at[i, "y"]) for i, j in matched]
    return dict(matched=len(change), fail_pass=change.count(1), pass_fail=change.count(-1))


def consensus(options, scores, chosen, block, logged, pairs=()):
    summary = {"n": len(block), "supported": options.row.nunique(), "flagged": 0,
               "higher": 0, "lower": 0}
    if options.empty:
        return summary, pd.DataFrame()
    tmp = options.copy()
    tmp["margin"] = scores[chosen]
    # 两种 LightGBM 共用一个基础模型，不重复计票。
    votes = scores.drop(columns="LightGBM_R2R") if "LightGBM_R2R" in scores else scores
    tmp["votes"] = (votes > 0).sum(axis=1)
    tmp = tmp[(tmp.margin >= MIN_MARGIN) & (tmp.votes >= len(votes.columns) - 1)]
    best = tmp.sort_values("margin", ascending=False, kind="stable").drop_duplicates("row").copy()
    summary.update(flagged=len(best), higher=int((best.new_value > best.value).sum()),
                   lower=int((best.new_value < best.value).sum()))
    summary.update(overlap(best, block, pairs))
    best["observed_pass"] = block.y.loc[best.row].to_numpy()
    best["pred_logged"] = logged.loc[best.row].to_numpy()
    best["pred_untried"] = best.pred_logged + best.margin
    best[["df", "ratio", "ratio_alt"]] /= 100
    return summary, best.drop(columns=["bin", "row"]).rename(
        columns={"size": "support_count", "nunique": "support_days"})
