"""历史可比性、方向变化和跨期偏移。全部统计均在回放完成后解释。"""
import numpy as np
import pandas as pd

from dose_metrics import compare
from dose_projection import overlap_geometry
from samples import MOVES


def pair_deltas(a, state):
    mid = a[a.df.between(26, 50)]
    pairs = compare(mid, state)
    a0, a1 = mid.loc[pairs.i], mid.loc[pairs.j]
    pairs["change"] = (a0.residual.to_numpy()-a1.residual.to_numpy())*pairs.large/100
    pairs["win"] = (pairs.y1-pairs.y0)*pairs.large
    pairs["gap"] = pd.cut(pairs.step, [0, 2, 4, 6, 10, 15, np.inf])
    for label, g in pairs.groupby("gap", observed=True):
        yield dict(group=str(label), n=len(g), avg_change=g.change.mean(),
                   median_change=g.change.median(), sd=g.change.std(), avg_step=g.step.mean(),
                   median_hours=g.gap_hr.median(), prefer_up=int((g.win > 0).sum()),
                   prefer_down=int((g.win < 0).sum()), tied=int((g.win == 0).sum()))


def drift(a, state):
    mid = a.df.between(26, 50)
    data = a.loc[mid].join(overlap_geometry(a.loc[mid], state.loc[mid]))
    data["gain"] = -data.move0/data.value
    data["day"] = data.time.dt.strftime("%Y-%m-%d")
    data["period"] = data.time.dt.strftime("%Y-%m")
    data.loc[data.day.between("2026-12-01", "2026-12-03"), "period"] = "12/01-03"
    data.loc[data.day == "2026-12-04", "period"] = "12/04"
    data.loc[data.day.between("2026-12-08", "2026-12-25"), "period"] = "12/08-25"
    data["df_bin"] = (data.df-26)//5
    for cols in [["day"], ["period"], ["period", "pos"], ["period", "df_bin"]]:
        for key, g in data.groupby(cols, observed=True):
            names = dict(zip(cols, key))
            drift_key = "/".join(cols)
            yield dict(by=drift_key, **names, n=len(g), rate=g.y.mean(), df=g.df.mean()/100,
                       mean_p=g.mean_point.mean()/100, median_gain=g.gain.median(),
                       median_cross=g.across.abs().median()/100, median_remainder=g.remainder.median()/100,
                       not_axial=int((~g.possible).sum()), post_ok_not_axial=int(g.y[~g.possible].sum()))


def conditional_shift(a, state):
    """仅在两时段都出现且原动作、厂别和初差相同的格子内比较。"""
    mid = a.loc[a.df.between(26, 50)].join(state[["average"]])
    mid["gain"] = -mid.move0/mid.value
    mid["mean_p"] = mid.average/100
    for before, pivot, after, end in [
            ("2026-11-01", "2026-12-01", "2026-12-08", "2026-12-26"),
            ("2026-12-01", "2026-12-04", "2026-12-08", "2026-12-26")]:
        parts = []
        for start, stop in [(before, pivot), (after, end)]:
            bins = mid[(mid.time >= start) & (mid.time < stop)]
            g = bins.groupby(["factory", "pos", "df", "value"])
            parts.append(g.agg(n=("y", "size"), rate=("y", "mean"), p=("mean_p", "mean"),
                               gain=("gain", "mean")))
        paired = parts[0].join(parts[1], how="inner", lsuffix="_a", rsuffix="_b")
        if paired.empty:
            continue
        w = paired[["n_a", "n_b"]].min(axis=1)
        stats = {k: np.average(paired[k], weights=w) for k in paired if not k.startswith("n_")}
        yield dict(first=before, first_end_exclusive=pivot, second=after,
                   second_end_exclusive=end, cells=len(w), matched_weight=w.sum(), **stats)


def position_gaps(a):
    """相邻推点组在同厂、同日、同初差、同指令的共同格子内比较。"""
    mid = a[a.df.between(26, 50)].copy()
    mid["day"] = mid.time.dt.normalize()
    mid["gain"] = -mid.move0 / mid.value
    mid["period"] = mid.time.dt.strftime("%Y-%m")
    mid.loc[mid.time.between("2026-12-01", "2026-12-08", inclusive="left"), "period"] = "12/01-07"
    mid.loc[mid.time.between("2026-12-08", "2026-12-26", inclusive="left"), "period"] = "12/08-25"
    for period, block in mid.groupby("period"):
        grouped = block.groupby(["pos", "day", "factory", "df", "value"])
        cells = grouped.agg(n=("y", "size"), rate=("y", "mean"), gain=("gain", "mean"))
        present = set(block.pos)
        for pos in range(1, 13):
            other = pos % 12 + 1
            if not {pos, other} <= present:
                continue
            paired = cells.loc[pos].join(cells.loc[other], how="inner", lsuffix="_a", rsuffix="_b")
            if paired.empty:
                continue
            weights = paired[["n_a", "n_b"]].min(axis=1)
            stats = {k: np.average(paired[k], weights=weights) for k in paired if not k.startswith("n_")}
            yield dict(period=period, pos_a=pos, pos_b=other, cells=len(weights),
                       days=paired.index.get_level_values("day").nunique(), weight=weights.sum(), **stats)


def directional_comparisons(a, state, pairs, month, part):
    """同场景两种动作方向下，首次响应与重复测量自然波动的量级对照。"""
    if pairs.empty:
        return
    i, j = pairs.i, pairs.j
    z0, z1 = a.loc[i, MOVES].to_numpy(), a.loc[j, MOVES].to_numpy()
    signed = (z0-z1)*pairs.large.to_numpy()[:, None]/100
    for name, mask in [("all", pairs.step > 0), ("near", pairs.near),
                       ("tight", pairs.tight), ("step12", pairs.step <= 2)]:
        if not mask.any():
            continue
        effect = signed[mask, 0]
        yield dict(month=month, part=part, subset=name, n=len(effect),
                   mean_step=pairs.step[mask].mean(), mean_change=effect.mean(),
                   sd=effect.std(), abs_middle=np.median(np.abs(effect)),
                   weak_or_reverse_split=np.mean((a.loc[i, "outcome"].to_numpy()[mask] == "same_side")
                                                  != (a.loc[j, "outcome"].to_numpy()[mask] == "same_side")))
