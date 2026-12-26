"""按更早一颗的输入评价两个比例，使用同一把尺衡量所有方法。"""
import numpy as np
import pandas as pd

from dose_features import MAX_STEP
from dose_support import comparable
from policy import matched_pairs
from response import diameters

EPS = 1e-8


def compare(block, state):
    i, j = matched_pairs(block).T
    first, last = block.loc[i], block.loc[j]
    pairs = pd.DataFrame({"i": i, "j": j, "df": first.df.to_numpy(),
                          "day": first.time.dt.normalize().to_numpy(),
                          "gap_hr": (last.time.to_numpy()-first.time.to_numpy())/np.timedelta64(1, "h"),
                          "v0": first.value.to_numpy(), "v1": last.value.to_numpy(),
                          "y0": first.y.to_numpy(), "y1": last.y.to_numpy()})
    pairs["step"] = (pairs.v1 - pairs.v0).abs()
    pairs["near"] = pairs.step <= MAX_STEP * pairs.v0
    dz = diameters(state.loc[i])-diameters(state.loc[j])
    pairs["rms"] = np.sqrt(np.mean(dz**2, axis=1))
    pairs["tight"] = pairs.near & (pairs.rms <= 4) & (pairs.gap_hr <= 4)
    pairs["large"] = np.sign(pairs.v1 - pairs.v0)
    return pairs


def order(model, a, state, pairs):
    if pairs.empty:
        return np.array([])
    s = state.loc[pairs.i]
    x1 = model.score(s, a.ratio.loc[pairs.j].to_numpy(), pairs.v1.to_numpy())
    x0 = model.score(s, a.ratio.loc[pairs.i].to_numpy(), pairs.v0.to_numpy())
    return np.where(abs(x1-x0) < EPS, 0, np.sign(x1-x0))


def mark_supported(pairs, options):
    """只标记在前件当时按执行规则确实能选到的后件指令。"""
    if options.empty:
        pairs["available3"] = False
        return
    seen = options.loc[comparable(options), ["row", "proposed"]]
    supported = pd.MultiIndex.from_frame(seen)
    commands = pd.MultiIndex.from_frame(pairs[["i", "v1"]])
    pairs["available3"] = commands.isin(supported) & (pairs.step >= 3)


def summarize(pairs, algorithms, month, split):
    different = pairs.y0 != pairs.y1
    right = np.sign(pairs.y1 - pairs.y0)
    for name in algorithms:
        points = (pairs[name] * right + 1)/2
        for section, flag in [("all", pairs.step > 0), ("near", pairs.near),
                              ("tight", pairs.tight), ("step12", pairs.step <= 2),
                              ("near3", pairs.near & (pairs.step > 2)),
                              ("available3", pairs.get("available3", pairs.step < 0)),
                              ("low", pairs.df <= 35), ("high", pairs.df > 35)]:
            use = different & flag
            yield dict(month=month, part=split, model=name, subset=section,
                       total=int(flag.sum()), n=int(use.sum()), wins=float(points[use].sum()),
                       ties=int((pairs.loc[use, name] == 0).sum()), score=points[use].mean(),
                       pick_larger=((1+pairs.loc[use, name]*pairs.loc[use, "large"])/2).mean())


def stratified_bootstrap(test_pairs, names):
    rng = np.random.default_rng(125)
    for group in ["all", "near", "tight", "available3"]:
        g = test_pairs[test_pairs.y0 != test_pairs.y1]
        if group != "all" and group not in g:
            continue
        if group != "all":
            g = g[g[group]]
        if g.empty:
            continue
        diff = g[names].sub(g.large, axis=0).mul((g.y1-g.y0)/2, axis=0)
        by_day = diff.groupby(g.day).sum()
        sizes = g.groupby("day").size().to_numpy()
        picks = rng.integers(len(sizes), size=(3000, len(sizes)))
        for name in names:
            totals = by_day[name].to_numpy()[picks].sum(axis=1)
            low, high = np.quantile(totals/sizes[picks].sum(axis=1), [.025, .975])
            yield dict(subset=group, model=name, days=len(sizes), n=len(g),
                       vs_larger=diff[name].mean(), low=low, high=high)


def diagnostics(a, state, period):
    mid = a.df.between(26, 50)
    d = a.loc[mid & (a.time.dt.to_period("M") == period)].copy()
    if d.empty:
        return
    d["day"] = d.time.dt.normalize()
    d["interval"] = pd.cut(d.df, [25, 30, 35, 40, 45, 50])
    d["commands"] = d.groupby(["factory", "pos", "df", "day"]).value.transform("nunique")
    for field in ["interval", "pos", "ratio", None]:
        groups = d.groupby(field, observed=True) if field else [("all", d)]
        for key, group in groups:
            yield dict(month=str(period), by=field or "all", key=str(key), n=len(group),
                       pass_rate=group.y.mean(), one_cmd=int((group.commands == 1).sum()),
                       common_ratio=group.ratio.mode().iloc[0]/100,
                       common_fraction=group.ratio.value_counts(normalize=True).iloc[0],
                       mean_bad=state.loc[group.index, "bad"].mean(),
                       **{k: int((group.outcome == k).sum()) for k in
                          ["pass", "same_side", "reverse_side", "other_diameter"]})
