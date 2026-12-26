"""多推离线规则。历史统计按折冻结，评分函数只接收推动之前的状态及候选动作。"""
from dataclasses import dataclass

import numpy as np
import pandas as pd

from cycle_samples import Z
from samples import LIMIT, MOVES, command

BINS, CELLS = 12, 2*3*12*12
ALTS = 12
SLOTS = ["factory", "step", "pos", "df", "initial", "average", "direction",
         "prev_pos", "prev_df", "prev_gain", "prev_ratio", "prev_value",
         "prev_residual", "drop", "prev_movement", *Z]
SIMPLE = ["larger", "flip_down", "lookup", "median", "last20", "self_gain", "six_median",
          "six_recent", "intervals"]


def current(a):
    return a[SLOTS].reset_index(drop=True).copy()


def cell(s):
    factory = s.factory.eq("46").to_numpy(int)
    stage = np.minimum(3, s.step.to_numpy(int))-1
    point = s.pos.to_numpy(int)-1
    bucket = np.clip((s.df.to_numpy(int)-16)//5, 0, BINS-1)
    return ((factory*3+stage)*12+point)*BINS+bucket


def stage_band(key):
    return (key//(12*BINS))*BINS + key % BINS


def shrunk_rate(train):
    base = train.groupby("group").y.transform("mean")
    tmp = train.assign(prior=base)
    stats = tmp.groupby(["group", "ratio"]).agg(n=("y", "size"), days=("day", "nunique"),
                                                 ok=("y", "sum"), prior=("prior", "first"))
    stats["score"] = (stats.ok+8*stats.prior)/(stats.n+8)
    return stats.reset_index().sort_values(["group", "n", "ratio"], ascending=[True, False, True])


def action_table(train):
    lookup = shrunk_rate(train)
    minimum = np.where((lookup.group//(12*BINS)) % 3 == 0, 10, 4)
    used = lookup[(lookup.n >= minimum) & (lookup.days >= 2)].copy()
    used["col"] = used.groupby("group").cumcount()
    used = used[used.col < ALTS]
    alts = np.zeros((CELLS, ALTS), int)
    alts[used.group, used.col] = used.ratio
    ref = train.groupby("stage").ratio.agg(lambda g: g.mode().iloc[0])
    fallback = pd.Series(stage_band(np.arange(CELLS))).map(ref).fillna(train.ratio.mode().iloc[0])
    recipe = fallback.to_numpy(int)
    top = lookup.drop_duplicates("group")
    recipe[top.group] = top.ratio.astype(int)
    return alts, recipe, lookup


def median_table(train, last=None):
    # 各项为每单位修正值引起的带方向变化。近 20 次推动按完成复测时间排列。
    data = -train[MOVES].div(train.value, axis=0)
    data["group"] = train.group
    data["stage"] = train.stage
    fallback = data.groupby("stage")[MOVES].median()
    if last:
        data = data.groupby("group").tail(last)
    median = data.groupby("group")[MOVES].median().reindex(range(CELLS))
    prior = fallback.reindex(stage_band(np.arange(CELLS))).set_axis(range(CELLS))
    return median.fillna(prior).fillna(0.).to_numpy()


def empirical_library(t):
    """按点号和偏差档保留最近 64 个六向实测响应向量，少于 5 次回退组中位数。"""
    data = np.full((CELLS, 64, 6), np.nan)
    latest = t.groupby("group").tail(64)
    rank = latest.groupby("group").cumcount().to_numpy()
    data[latest.group, rank] = -latest[MOVES].to_numpy() / latest.value.to_numpy()[:, None]
    return data


@dataclass
class Choices:
    row: np.ndarray
    ratio: np.ndarray
    value: np.ndarray
    base: np.ndarray
    supported: np.ndarray

    def best(self, score):
        """每颗的原指令排第一，同分保持原值，其次选择步长小者。"""
        top = np.maximum.reduceat(score, self.base)
        ties = score >= top[self.row]-1e-8
        ix = np.arange(len(score))
        return np.minimum.reduceat(np.where(ties, ix, len(ix)), self.base)


class Bank:
    def __init__(self, history):
        t = history[history.clean].sort_values("end", kind="stable").reset_index(drop=True)
        if t.empty or not t.step.between(1, 4).all():
            raise ValueError("缺少干预前训练记录")
        t["group"], t["day"] = cell(t), t.end.dt.normalize()
        t["stage"] = stage_band(t.group)
        self.alts, self.recipe, stats = action_table(t)
        self.median = median_table(t)
        self.last = median_table(t, 20)
        self.library = empirical_library(t)
        self.base = t.groupby("group").y.mean().reindex(range(CELLS)).fillna(t.y.mean()).to_numpy()
        self.rate = stats.set_index(["group", "ratio"]).score
        self.levels = t.groupby(["group", "ratio"]).average.median()
        self.training = t

    def table_score(self, keys, ratio):
        index = pd.MultiIndex.from_arrays([keys, ratio])
        score = self.rate.reindex(index).to_numpy()
        return np.where(np.isfinite(score), score, self.base[keys])

    def interval_score(self, keys, z, value):
        parts = []
        for i in range(0, len(value), 512):
            sl = slice(i, i+512)
            rates = self.library[keys[sl]]
            n = np.isfinite(rates[:, :, 0]).sum(axis=1)
            residual = z[sl, None, :] - rates*value[sl, None, None]
            ok = np.max(np.abs(residual), axis=2) <= LIMIT+1e-8
            fallback = np.max(np.abs(z[sl]-self.median[keys[sl]]*value[sl, None]), axis=1)
            parts.append(np.where(n>=5, ok.sum(axis=1)/np.maximum(n, 1), fallback<=LIMIT))
        return np.concatenate(parts)

    def choices(self, s, original):
        keys = cell(s)
        df = s.df.to_numpy(int)
        ref = command(df, original)
        rr = self.alts[keys]
        values = command(df[:, None], rr)
        diff = np.abs(values-ref[:, None])
        known = (rr == original[:, None]).any(axis=1) & (df <= 60) & (df > LIMIT)
        valid = (rr > 0) & (diff >= 1) & (diff*100 <= 15*ref[:, None]) & known[:, None]
        # 保留频次最高的同指令比例。原指令作为允许原地不动的基线。
        i, k = np.nonzero(valid)
        rows = np.r_[np.arange(len(s)), i]
        ratio, value = np.r_[original, rr[i, k]], np.r_[ref, values[i, k]]
        index = np.lexsort((np.abs(value-ref[rows]), rows))
        rows, ratio, value = rows[index], ratio[index], value[index]
        keep = ~pd.MultiIndex.from_arrays([rows, value]).duplicated()
        rows, ratio, value = rows[keep], ratio[keep], value[keep]
        base = np.flatnonzero(np.r_[True, rows[1:] != rows[:-1]])
        return Choices(rows, ratio, value, base, np.bincount(rows, minlength=len(s)) > 1)


def gain_score(df, gain, v):
    # 目标留 0.08 同侧余量。非正或过小的响应视为不可靠，给同分。
    return np.where(gain > .05, -np.abs(df-8-gain*v), 0.)


def simple_scores(bank, s, row, ratio, value, names=SIMPLE):
    keys = cell(s)[row]
    df = s.df.to_numpy()[row]
    direction = s.direction.to_numpy()[row]
    median, last = bank.median[keys], bank.last[keys]
    prev = np.clip(s.prev_gain.to_numpy()[row], 0, 1.5)
    transfer = np.where(direction == "same", .50, np.where(direction == "opposite", .25, 0.))
    blended = (1-transfer)*last[:, 0] + transfer*prev
    z = s[Z].to_numpy()[row]
    result = {"larger": value.astype(float),
            "flip_down": np.where(direction == "opposite", -value, value).astype(float),
            "median": gain_score(df, median[:, 0], value),
            "last20": gain_score(df, last[:, 0], value),
            "self_gain": gain_score(df, blended, value),
            "six_median": LIMIT-np.abs(z - median*value[:, None]).max(axis=1),
            "six_recent": LIMIT-np.abs(z - last*value[:, None]).max(axis=1)}
    if "intervals" in names:
        result["intervals"] = bank.interval_score(keys, z, value)
    if "lookup" in names:
        result["lookup"] = bank.table_score(keys, ratio)
    return result


def on_retest(s, bank, opts):
    """首推不动；复推只调整能同时改善最大差、且不会让原直径反向超差的档位。"""
    idx, row = opts.base, opts.row
    z = s[Z].to_numpy()[row]
    motion = bank.median[cell(s)[row]]*opts.value[:, None]
    post = z-motion
    peak = np.abs(post).max(axis=1)
    gain = peak[idx[row]]-peak
    change = opts.value-opts.value[idx[row]]
    opposite = s.direction.eq("opposite").to_numpy()[row]
    valid = (s.step.to_numpy()[row] > 1) & (post[:, 0] >= -LIMIT)
    valid &= (~opposite | (change < 0)) & (gain >= .5-1e-8)
    return opts.best(np.where(valid, gain, 0.))


def one_step_rule(s, choices, mode="one_step"):
    """基线把同点恶化也列作停滞。steady 排除所有恶化，flip_only 不主动升档。"""
    base = choices.value[choices.base]
    slow = (s.direction == "same") & (s["drop"] <= 3)
    if mode == "steady":
        slow &= s["drop"] >= 0
    elif mode == "flip_only":
        slow &= False
    elif mode != "one_step":
        raise ValueError("未知的复推档位规则")
    sign = np.where(s.direction == "opposite", -1, np.where(slow, 1, 0))
    delta = (choices.value-base[choices.row])*sign[choices.row]
    return choices.best(np.where(delta > 0, 1/(1+np.maximum(0, delta)), 0.))


def front_rule(s, bank, opts, *, crossing):
    """仅首推比较历史六向中位数与最近20颗，两者均支持才动；复推固定走一档规则。"""
    result = one_step_rule(s, opts)
    if not s.step.eq(1).any():
        return result
    rows = opts.row
    keys = cell(s)[rows]
    ref = opts.base[rows]
    delta = np.abs(opts.value-opts.value[ref])
    levels = bank.levels.reindex(pd.MultiIndex.from_arrays([keys, opts.ratio])).to_numpy()
    compatible = np.abs(levels-s.average.to_numpy()[rows]) <= 3+1e-8
    valid = (s.step.to_numpy()[rows] == 1) & (delta >= 3) & compatible & compatible[ref]
    z = s[Z].to_numpy()[rows]
    for gain in [bank.median, bank.last]:
        post = z - gain[keys]*opts.value[:, None]
        peak = np.abs(post).max(axis=1)
        valid &= (peak[ref]-peak >= .5-1e-8) & (post[:, 0] >= -LIMIT)
        if crossing:
            valid &= (peak[ref] > LIMIT+1e-8) & (peak <= LIMIT+1e-8)
    best = opts.best(np.where(valid, 1/(1+delta), 0.))
    return np.where(s.step.eq(1), best, result)
