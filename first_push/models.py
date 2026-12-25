"""固定超参数。只用训练段拟合基模型，单独的后续窗口校准概率。"""
from collections import defaultdict
from copy import deepcopy
from heapq import heappop, heappush

import numpy as np
import pandas as pd
from catboost import CatBoostClassifier
from lightgbm import LGBMClassifier
from scipy.special import expit, logit
from sklearn.ensemble import ExtraTreesClassifier
from sklearn.linear_model import LogisticRegression
from sklearn.neural_network import MLPClassifier
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import StandardScaler

from features import BASE
from response import ResponseKNN
from samples import MOVES

SEED = 20261225
THREADS = 4


class TemporalMLP:
    """训练段最后 10% 单独做早停，避免打乱时间并避免随机划分内部验证集。"""
    def fit(self, x, y):
        cut = int(len(x) * 0.9)
        self.scaler = StandardScaler().fit(x.iloc[:cut])
        data = self.scaler.transform(x)
        net = MLPClassifier(hidden_layer_sizes=(64, 32), batch_size=256,
                            alpha=0.1, random_state=SEED)
        best, stale = np.inf, 0
        for epoch in range(1, 66):
            net.partial_fit(data[:cut], y.iloc[:cut], classes=[0, 1])
            pred = net.predict_proba(data[cut:])[:, 1]
            loss = np.mean((pred - y.iloc[cut:].to_numpy())**2)
            if loss < best - 0.0001:
                self.net, self.epoch = deepcopy(net), epoch
                best, stale = loss, 0
            else:
                stale += 1
            if stale >= 8:
                break
        return self

    def predict_proba(self, x):
        return self.net.predict_proba(self.scaler.transform(x))


def delayed_offsets(a, probabilities):
    """按厂别、偏差段更新对数几率截距，只消费已经完成的复测。"""
    pending, offsets, bias = [], {}, defaultdict(float)
    for i, r in a[["time", "end", "factory", "df", "y"]].iterrows():
        while pending and pending[0][0] < r.time:
            _, _, key, error = heappop(pending)
            bias[key] = np.clip(bias[key] + 0.15 * error, -1, 1)
        key = (r.factory, int(np.searchsorted([25, 50, 60], r.df)))
        offsets[i] = bias[key]
        p = expit(logit(probabilities.at[i]) + offsets[i])
        heappush(pending, (r.end, i, key, r.y - p))
    return pd.Series(offsets)


def tree():
    return LGBMClassifier(n_estimators=180, learning_rate=0.045, num_leaves=19,
                          min_child_samples=55, reg_lambda=2, random_state=SEED,
                          n_jobs=THREADS, deterministic=True, force_col_wise=True,
                          verbosity=-1)


def algorithms(static, all_cols):
    yield "DF_ratio", BASE, tree()
    yield "DF_ratio_point", BASE + ["pos", "factory46"], tree()
    yield "Shape", static, tree()
    yield "Logistic", all_cols, make_pipeline(
        StandardScaler(), LogisticRegression(C=0.25, max_iter=800))
    yield "ExtraTrees", all_cols, ExtraTreesClassifier(
        n_estimators=220, min_samples_leaf=12, max_features=0.65, random_state=SEED,
        n_jobs=THREADS)
    yield "MLP", all_cols, TemporalMLP()
    yield "ResponseKNN", all_cols, ResponseKNN()
    yield "LightGBM", all_cols, tree()
    yield "LightGBM_R2R", all_cols, tree()
    yield "CatBoost", all_cols, CatBoostClassifier(
        iterations=300, learning_rate=0.065, depth=6, l2_leaf_reg=4, verbose=False,
        allow_writing_files=False, random_seed=SEED, thread_count=THREADS)


class Predictor:
    def __init__(self, columns, model):
        self.columns = columns
        self.model = model
        self.calibrator = LogisticRegression(C=1.0)
        self.offsets = None

    def score(self, x):
        prob = self.model.predict_proba(x[self.columns])[:, 1]
        return logit(np.clip(prob, 1e-5, 1 - 1e-5)).reshape(-1, 1)

    def fit(self, x, a, train, calibration):
        target = a[MOVES] if isinstance(self.model, ResponseKNN) else a.y
        self.model.fit(x.loc[train, self.columns], target.loc[train])
        self.calibrator.fit(self.score(x.loc[calibration]), a.y.loc[calibration])
        return self

    def predict(self, x):
        odds = self.calibrator.decision_function(self.score(x))
        if self.offsets is not None:
            odds += self.offsets.loc[x.index].to_numpy()
        return expit(odds)
