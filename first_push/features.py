"""所有特征都必须在首推决策时已知。近期状态按复测完成时间更新。"""
from collections import defaultdict, deque
from heapq import heappop, heappush

import numpy as np
import pandas as pd

from samples import LIMIT, command
from source import POINTS

BASE = ["df", "ratio", "value"]
ANGLE = np.pi * np.arange(12) / 6


def with_action(x, ratio):
    out = x.copy()
    out["ratio"] = ratio
    out["value"] = command(out.df, out.ratio)
    return out


def geometry_features(a):
    p = a[POINTS].to_numpy(float)
    # 相对点号对齐后仍保留绝对点号，避免抹去工装方向性。
    idx = (a.pos.to_numpy(int)[:, None] - 1 + np.arange(12)) % 12
    relative = np.take_along_axis(p, idx, axis=1)
    z = relative[:, 6:] - relative[:, :6]
    x = a[BASE + ["pos"]].copy().astype(float)
    x["factory46"] = (a.factory == "46").astype(int)
    x["cos"], x["sin"] = np.cos((a.pos-1)*np.pi/6), np.sin((a.pos-1)*np.pi/6)
    x["second"] = np.sort(np.abs(z), axis=1)[:, -2]
    x["bad"] = (np.abs(z) > LIMIT).sum(axis=1)
    x["average"] = p.mean(axis=1)
    x["peak_gap"] = x.df - x.second
    for i in range(12):
        x[f"rel{i}"] = relative[:, i]
    for i in range(1, 6):
        x[f"diff{i}"] = z[:, i]
    harmonic = np.array([np.cos(ANGLE), np.sin(ANGLE)])
    xy = relative @ harmonic.T / 6
    x["along"], x["across"] = xy.T
    residual = relative - xy @ harmonic - p.mean(axis=1)[:, None]
    x["shape_error"] = np.sqrt(np.square(residual).mean(axis=1))
    return x


class History:
    def __init__(self):
        self.recent = deque(maxlen=15)
        self.hour = deque()
        self.ewma = None
        self.last = None

    def observe(self, end, result):
        self.recent.append(result)
        self.hour.append((end, result))
        alpha = 2 / 31
        self.ewma = result if self.ewma is None else self.ewma + alpha * (result - self.ewma)
        self.last = end

    def read(self, now):
        while self.hour and self.hour[0][0] < now - 3600:
            self.hour.popleft()
        if not self.recent:
            return [0, 0, 48, 0.5, 0.5, 0.5, 0, 0, 0, 0]
        hour_rate = (1 + sum(r[0] for _, r in self.hour)) / (2 + len(self.hour))
        return [len(self.recent), len(self.hour), min(48, (now-self.last)/3600),
                hour_rate, np.mean([r[0] for r in self.recent]), *self.ewma]


def history_features(a):
    if not a.time.is_monotonic_increasing or not (a.end > a.time).all():
        raise ValueError("首推或复测时间无效")
    histories, pending, result = defaultdict(History), [], []
    keys = ["time", "end", "factory", "pos", "df", "value", "y", "residual"]
    for i, row in enumerate(a[keys].itertuples(index=False)):
        now = row.time.value / 1e9
        while pending and pending[0][0] < now:
            end, _, group, obs = heappop(pending)
            histories[group].observe(end, obs)
        group = (row.factory, row.pos)
        result.append(histories[group].read(now))
        response = row.df - row.residual
        obs = np.array([row.y, response / max(1, row.value), row.df,
                        row.value, row.residual < -LIMIT], dtype=float)
        heappush(pending, (row.end.value/1e9, i, group, obs))
    cols = ["n15", "nhour", "age", "hour", "rate15", "ewma", "gain", "past_df",
            "past_value", "reverse"]
    return pd.DataFrame(result, columns=cols, index=a.index)


def features(a):
    x = geometry_features(a)
    return x.join(history_features(a)), list(x.columns)
