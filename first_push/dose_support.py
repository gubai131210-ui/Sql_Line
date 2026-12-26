"""用初测几何和共同读数过滤跨期候选。计数和天数不依赖成功标签。"""
from collections import defaultdict

import numpy as np

from response import diameters

CONTEXT = ["near_original", "days_original", "near_alt", "days_alt", "common_days"]
MIN_SIMILAR, MIN_DAYS = 3, 2


class SupportIndex:
    """同一复测日只计一天，决策当天尚未结束，整天不参与。"""
    def __init__(self, a, state):
        if not a.index.equals(state.index) or not a.index.is_unique:
            raise ValueError("历史初测和状态没有逐行对齐")
        self.offset = {key: i for i, key in enumerate(a.index)}
        self.today = a.time.to_numpy(dtype="datetime64[D]").astype("int64")
        self.days = a.end.to_numpy(dtype="datetime64[D]").astype("int64")
        self.z, self.p = diameters(state), state.average.to_numpy()
        self.keys = list(zip(a.factory, a.pos, (a.df-16)//5))
        by_key = defaultdict(list)
        for i, ratio in enumerate(a.ratio):
            by_key[self.keys[i], ratio].append(i)
        self.groups = {k: np.asarray(v) for k, v in by_key.items()}

    def neighbors(self, row, ratio):
        i = self.offset[row]
        ids = self.groups.get((self.keys[i], ratio))
        if ids is None:
            return 0, set()
        age = self.today[i] - self.days[ids]
        same = (age >= 1) & (age <= 60) & (np.abs(self.p[ids]-self.p[i]) <= 3+1e-8)
        ids = ids[same]
        dz = self.z[ids]-self.z[i]
        match = (np.abs(dz[:, 0]) <= 2) & (np.sum(dz*dz, axis=1) <= 6*4**2)
        return int(match.sum()), set(self.days[ids[match]])

    def attach(self, options):
        if options.empty:
            return
        original = {}
        result = []
        for opt in options[["row", "ratio", "alt"]].itertuples(index=False):
            if opt.row not in original:
                original[opt.row] = self.neighbors(opt.row, opt.ratio)
            n, d = original[opt.row]
            m, e = self.neighbors(opt.row, opt.alt)
            result.append((n, len(d), m, len(e), len(d & e)))
        options[CONTEXT] = np.asarray(result)


def comparable(options):
    return ((options.near_original >= MIN_SIMILAR) & (options.near_alt >= MIN_SIMILAR)
            & (options.days_original >= MIN_DAYS) & (options.days_alt >= MIN_DAYS))
