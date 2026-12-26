"""按厂别与推点滚动更新六向响应，在不同斜率假设下检查候选是否稳健。"""
from collections import defaultdict

import numpy as np
from scipy.special import expit

from dose_features import band
from dose_projection import COS
from dose_support import comparable
from response import diameters
from samples import LIMIT, MOVES

SLOPES = np.array([.25, .50, .75])
MIN_EFFECTIVE = 15
RECENT_COLUMNS = ["effective_n", "recent_base", "recent_alt", "worst_gain",
                  "worst_reverse", "worst_excess_change", "cross_score"]


def crossing_margin(old, new, w):
    """对失去原本合格的风险加倍扣分，再扣邻居差异项；只作排序，不是置信下界。"""
    if not len(w) or old is None or new is None:
        return np.nan
    step = new-old
    utility = step + np.minimum(step, 0)
    mean = utility @ w
    variation = np.sqrt(((utility-mean[:, None])**2) @ (w**2))
    return np.min(mean-variation)


class RecentTransfer:
    """每个候选共用同一批已复测邻居，不用当前动作、复测或后件结果选邻居。"""
    def __init__(self, a, state):
        if not a.index.equals(state.index) or not a.index.is_unique:
            raise ValueError("回放索引不一致")
        self.idx = {key: i for i, key in enumerate(a.index)}
        self.key = list(zip(a.factory, a.pos))
        self.start = a.time.to_numpy(dtype="datetime64[ns]").astype("int64")
        self.end = a.end.to_numpy(dtype="datetime64[ns]").astype("int64")
        self.z, self.p = diameters(state), state.average.to_numpy()
        self.v, self.moves = a.value.to_numpy(), a[MOVES].to_numpy()
        groups = defaultdict(list)
        for i in np.argsort(self.end, kind="stable"):
            if 26 <= self.z[i, 0] <= 50:
                groups[self.key[i]].append(i)
        self.groups = {k: (self.end[ids], np.asarray(ids)) for k, ids in groups.items()}
        self.cache = {}

    def neighbors(self, i):
        if self.key[i] not in self.groups:
            return np.empty(0, int), np.empty(0)
        times, ids = self.groups[self.key[i]]
        now = self.start[i]
        day = 86400 * 10**9
        lo, hi = np.searchsorted(times, [now-14*day, now], side="left")
        ids = ids[lo:hi]
        keep = (np.abs(self.p[ids]-self.p[i]) <= 3+1e-8) & (np.abs(self.z[ids, 0]-self.z[i, 0]) <= 8)
        ids = ids[keep]
        # 形状相近、时间较近时权重高。时间项每三天减半。
        dz = self.z[ids]-self.z[i]
        cost = np.mean(dz**2, axis=1)/(2*4**2) + np.log(2)*(now-self.end[ids])/(3*day)
        nearest = np.argsort(cost, kind="stable")[:64]
        weight = np.exp(-cost[nearest])
        return ids[nearest], weight / weight.sum() if weight.size else weight

    def project(self, row, v):
        """在三个斜率下共同计算平滑合格分数、反向超差和平均超差量。"""
        i = self.idx[row]
        if i not in self.cache:
            self.cache[i] = self.neighbors(i)
        ids, w = self.cache[i]
        n = 1/(w @ w) if len(w) else 0
        if n < MIN_EFFECTIVE:
            return n, np.full(3, .5), np.full(3, np.nan), np.full(3, np.nan), None
        diff = SLOPES[:, None] * (v-self.v[ids])
        z = self.z[i] + self.moves[ids] - diff[:, :, None]*COS
        peak = np.abs(z).max(axis=2)
        smooth = expit((LIMIT+.5-peak)/1.25)
        return n, smooth @ w, (z[:, :, 0] < -LIMIT-1e-8) @ w, np.maximum(0, peak-LIMIT) @ w, smooth

    def score(self, state, ratio, value):
        return np.array([self.project(k, v)[1][1] for k, v in zip(state.index, value)])

    def coverage(self, rows):
        return np.array([len(self.cache[self.idx[k]][1]) > 0 and
                         np.sum(self.cache[self.idx[k]][1]**2) <= 1/MIN_EFFECTIVE for k in rows])

    def attach(self, opts):
        if opts.empty:
            return
        mid = opts.df.between(26, 50)
        data = []
        by_row = {}
        for item in opts.loc[mid, ["row", "value", "proposed"]].itertuples(index=False):
            if item.row not in by_row:
                by_row[item.row] = self.project(item.row, item.value)
            n, base, _, orig_excess, old = by_row[item.row]
            _, alt, reverse, excess, new = self.project(item.row, item.proposed)
            margin = crossing_margin(old, new, self.cache[self.idx[item.row]][1])
            data.append([n, base[1], alt[1], min(alt-base), max(reverse), max(excess-orig_excess), margin])
        opts[RECENT_COLUMNS] = np.nan
        if data:
            opts.loc[mid, RECENT_COLUMNS] = np.asarray(data)


def recent_filter(opts):
    eligible = (opts.df.between(26, 50) & comparable(opts)
                & (opts.effective_n >= MIN_EFFECTIVE) & (opts.worst_gain >= .02)
                & (opts.worst_excess_change < 0) & (opts.worst_reverse <= .05))
    return eligible & ((opts.proposed-opts.value).abs() >= 3)


def benefit_filter(opts):
    """比较跨线收益。两档在相似条件下至少有一天共存，额外检查六向预测。"""
    ok = recent_filter(opts) & (opts.common_days >= 1) & (opts.cross_score >= .02)
    joint = (opts.joint_alt-opts.joint >= .025-1e-8) & (opts.excess_alt < opts.excess)
    up = opts.proposed > opts.value
    direction = np.where(up, opts.weak > opts.flip, opts.weak < opts.flip)
    coherent = (opts.weak+opts.flip <= 1) & (opts.weak_alt+opts.flip_alt <= 1)
    return ok & joint & direction & coherent & (opts.reverse_alt <= .05) & (opts.ShapeResponse > 1e-8)


def recent_policy(batch, opts, *, benefit=False):
    """独立检验近期策略。不对重点区间以外的指令做变更。"""
    out = batch[["factory", "pos", "df", "ratio", "value"]].copy()
    out["band"] = out.df.map(band)
    out["chosen_ratio"], out["chosen_value"] = out.ratio, out.value
    out["options"] = opts.groupby("row").size().reindex(out.index, fill_value=0)
    if not opts.empty:
        eligible = opts[benefit_filter(opts) if benefit else recent_filter(opts)].copy()
        eligible["step"] = (eligible.proposed-eligible.value).abs()
        metric = "cross_score" if benefit else "worst_gain"
        ranked = eligible.sort_values([metric, "step", "support", "alt"],
                                      ascending=[False, True, False, True])
        best = ranked.drop_duplicates("row").set_index("row")
        out.loc[best.index, "chosen_ratio"] = best.alt
        out.loc[best.index, "chosen_value"] = best.proposed
    out["changed"] = out.value != out.chosen_value
    return out
