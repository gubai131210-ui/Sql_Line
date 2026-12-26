"""第二阶段。状态和动作分开，历史窗口只接收已完成的复测。"""
from collections import defaultdict, deque
from heapq import heappop, heappush

import numpy as np
import pandas as pd

from response import diameters
from samples import LIMIT, MOVES, command

DIMS = ["df", "diff1", "diff2", "diff3", "diff4", "diff5"]
MIN_OBS, MIN_DATES = 10, 2
MAX_STEP = 0.15


def band(df):
    return 0 if df < 26 else (1 if df <= 50 else 2)


def projected_intervals(z, move, actual):
    """局部比例响应假设。求六个 |z + move * v / actual| ≤16 区间的交。"""
    slope = move / actual[:, None]
    fixed = slope == 0
    slope = np.where(fixed, 1, slope)
    low, high = (-LIMIT-z)/slope, (LIMIT-z)/slope
    left = np.where(fixed, 0, np.minimum(low, high)).max(axis=1)
    right = np.where(fixed, np.inf, np.maximum(low, high)).min(axis=1)
    impossible = (fixed & (np.abs(z) > LIMIT)).any(axis=1)
    return np.maximum(left, 0), np.where(impossible, -1, right)


def split_failures(x, a):
    # 固定初测的推点坐标，判断复测最差方向是否与初测同向。正交或零初差并入同向。
    z = diameters(x)
    post = z + a[MOVES].to_numpy()
    ix = np.arange(len(a)), np.abs(post).argmax(axis=1)
    failed = np.abs(post[ix]) > LIMIT
    flipped = post[ix] * z[ix] < 0
    return failed & ~flipped, failed & flipped


def recent_state(a, x):
    """按厂别、点号和偏差段记录邻近 30 颗。间隔超过一天的响应不参与。"""
    rolling, pending, values = defaultdict(deque), [], []
    under, over = split_failures(x, a)
    for i, r in enumerate(a.itertuples(index=False)):
        while pending and pending[0][0] < r.time:
            end, _, k, obs = heappop(pending)
            rolling[k].append((end, obs))
        group = (r.factory, r.pos, band(r.df))
        recent = rolling[group]
        while recent and (len(recent) > 30 or recent[0][0] < r.time-pd.Timedelta(days=1)):
            recent.popleft()
        values.append(summarize(recent))
        move = [getattr(r, k)/r.value for k in MOVES]
        obs = [float(under[i]), float(over[i]), -r.move0/r.value, r.ratio, r.df, *move]
        heappush(pending, (r.end, i, group, obs))
    cols = ["count30", "weak30", "flip30", "median_gain", "gain_iqr", "r30", "d30"]
    return pd.DataFrame(values, columns=cols + [f"past_move{k}" for k in range(6)], index=x.index)


def summarize(recent):
    if not recent:
        return [0] * 13
    obs = np.array([v for _, v in recent])
    means = obs.mean(axis=0)
    sorted_gain = np.sort(obs[:, 2])
    q1, med, q3 = np.interp(np.array([.25, .5, .75])*(len(obs)-1), np.arange(len(obs)), sorted_gain)
    return [len(obs), means[0], means[1], med, q3-q1, means[3], means[4],
            *np.median(obs[:, 5:], axis=0)]


def state_features(a, original):
    if not original.index.equals(a.index) or not a.time.is_monotonic_increasing:
        raise ValueError("回放需要按时间排序且对齐")
    state = original.drop(columns=["ratio", "value"]).join(recent_state(a, original))
    state["sides"] = state.diff1 + state.diff5
    state["skew"] = state.diff2 + state.diff4
    state["weak_minus_flip"] = state.weak30 - state.flip30
    state["recent_residual"] = state.df * (1 - state.median_gain * 1.8)
    return state


def supported_set(a, test):
    """每个自然日开工前建立候选。统计前 60 个自然日已复测记录，跨日记录以复测日计。"""
    groups = ["factory", "pos", "bucket"]
    history = a[["factory", "pos", "ratio", "df", "end"]].copy()
    history["bucket"] = (history.df-16)//5
    history["completed"] = history.end.dt.normalize()
    history = history.groupby(groups+["ratio", "completed"]).size().rename("n").reset_index()
    batch = a.loc[test, ["time", "factory", "pos", "ratio", "df", "value"]].copy()
    batch["bucket"] = (batch.df-16)//5
    batch["row"] = batch.index
    batches = []
    for day, products in batch.groupby(batch.time.dt.normalize()):
        past = history[history.completed.between(day-pd.Timedelta(days=60), day, inclusive="left")]
        counts = past.groupby(groups+["ratio"]).n.agg(support="sum", days="size").reset_index()
        counts = counts[(counts.support >= MIN_OBS) & (counts.days >= MIN_DATES)]
        batches.append(products.merge(counts.rename(columns={"ratio": "alt"}), on=groups))
    if not batches:
        return pd.DataFrame(columns=[*batch.columns, "alt", "days", "support", "proposed"])
    opts = pd.concat(batches, ignore_index=True)
    opts["proposed"] = command(opts.df, opts.alt)
    delta = (opts.proposed-opts.value).abs()
    seen = opts.loc[opts.ratio == opts.alt, "row"]
    ok = (delta > 0) & (delta <= MAX_STEP*opts.value) & opts.row.isin(seen)
    unique = opts[ok].sort_values(["row", "support", "alt"], ascending=[True, False, True])
    return unique.drop_duplicates(["row", "proposed"]).reset_index(drop=True)
