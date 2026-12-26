"""借助近时异动作对估计响应斜率。六个有方向的差值保留相关性。"""
from dataclasses import dataclass

import numpy as np
import pandas as pd
from scipy.spatial import cKDTree
from sklearn.ensemble import ExtraTreesRegressor
from sklearn.linear_model import HuberRegressor

from models import SEED, THREADS
from policy import matched_pairs
from response import diameters
from samples import LIMIT, MOVES

COS = np.cos(np.arange(6) * np.pi / 6)
COS[3] = 0
SIN = np.sin(np.arange(6) * np.pi / 6)
NEIGHBORS = 80


def axial_window(z):
    """若位移仅沿推杆方向，求允许的位移区间和不可兼顾标志。"""
    variable = COS != 0
    bounds = [(z[:, variable] + sign*LIMIT) / COS[variable] for sign in [-1, 1]]
    lower = np.maximum(0, np.minimum(*bounds).max(axis=1))
    upper = np.maximum(*bounds).min(axis=1)
    possible = (np.abs(z[:, 3]) <= LIMIT) & (upper >= lower - 1e-8)
    return lower, upper, possible


def overlap_geometry(a, state):
    z = diameters(state)
    lo, hi, possible = axial_window(z)
    move = -a[MOVES].to_numpy()
    along, across = move @ COS / 3, move @ SIN / 3
    remainder = move - along[:, None]*COS - across[:, None]*SIN
    return pd.DataFrame(dict(possible=possible, width=np.where(possible, hi-lo, 0),
                             along=along, across=across, mean_point=state.average,
                             remainder=np.sqrt(np.mean(remainder**2, axis=1))), index=a.index)


def robust_slope(a):
    """同厂同点同初始差，按时间配对。只在历史段内估计，斜率属于观察性假设。"""
    i, j = matched_pairs(a).T
    delta = a.loc[j, "value"].to_numpy() - a.loc[i, "value"].to_numpy()
    delta_move = a.loc[i, MOVES].to_numpy() - a.loc[j, MOVES].to_numpy()
    keep = (np.abs(delta) >= 3) & (np.abs(delta) <= 24)
    if keep.sum() < 30:
        return 0.5, int(keep.sum())
    reg = HuberRegressor(fit_intercept=False, max_iter=200)
    reg.fit(delta[keep, None], delta_move[keep] @ COS / 3)
    return float(np.clip(reg.coef_[0], .05, 1.25)), int(keep.sum())


def predictors(state):
    # 对全周点值的共同平移不敏感。删去绝对均值和各点的共同零位。
    keep = state.drop(columns=["average"] + [f"rel{i}" for i in range(12)]).copy()
    for i in range(12):
        keep[f"centered{i}"] = state[f"rel{i}"] - state.average
    return keep


def coordinates(state):
    return np.column_stack((diameters(state)/9, state["cos"]*2, state["sin"]*2,
                            state.factory46*6, state.median_gain*4, state.weak30*2))


@dataclass
class Transfer:
    """近邻残差保留为完整六维向量，避免将六个方向假设为独立。"""
    slope: float
    n_pairs: int
    regressor: ExtraTreesRegressor
    neighborhood: cKDTree
    errors: np.ndarray

    @classmethod
    def fit(cls, train, cal, state):
        slope, pairs = robust_slope(train)
        observed = train[MOVES].to_numpy()
        offset = observed + slope * train.value.to_numpy()[:, None]*COS
        model = ExtraTreesRegressor(n_estimators=100, min_samples_leaf=15,
                                    max_features=0.6, random_state=SEED, n_jobs=THREADS)
        model.fit(predictors(state.loc[train.index]), offset)
        xcal = state.loc[cal.index]
        nominal = model.predict(predictors(xcal)) - slope * cal.value.to_numpy()[:, None]*COS
        errors = cal[MOVES].to_numpy() - nominal
        return cls(slope, pairs, model, cKDTree(coordinates(xcal)), errors)

    def central(self, state, v):
        base = diameters(state) + self.regressor.predict(predictors(state))
        return base - self.slope * v[:, None]*COS

    def distribution(self, state, v):
        # 分块限制候选数量多时的峰值内存。
        count = min(NEIGHBORS, len(self.errors))
        center = self.central(state, v)
        scores = []
        for start in range(0, len(v), 512):
            sl = slice(start, start+512)
            _, ix = self.neighborhood.query(coordinates(state.iloc[sl]), k=list(range(1, count+1)))
            residual = center[sl, None, :] + self.errors[ix]
            peak = np.max(np.abs(residual), axis=2)
            ok = np.mean(peak <= LIMIT + 1e-8, axis=1)
            reverse = np.mean(residual[:, :, 0] < -LIMIT - 1e-8, axis=1)
            expected_excess = np.maximum(0, peak-LIMIT).mean(axis=1)
            scores.append(np.column_stack((ok, reverse, expected_excess)))
        return np.concatenate(scores, axis=0)

    def score(self, state, ratio, value):
        return self.distribution(state, value)[:, 0]


class CentralMargin:
    def __init__(self, transfer):
        self.model = transfer

    def score(self, state, ratio, value):
        return LIMIT - np.max(np.abs(self.model.central(state, value)), axis=1)
