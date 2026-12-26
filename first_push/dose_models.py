"""逐颗比较候选动作。各种 score 只在同一方法、同一产品内部比较，未标定为实际收益。"""
import numpy as np
from scipy.special import expit, logit
from sklearn.ensemble import ExtraTreesRegressor
from sklearn.linear_model import LogisticRegression
from sklearn.preprocessing import StandardScaler

from dose_features import projected_intervals, split_failures
from dose_projection import CentralMargin, Transfer
from features import with_action
from models import SEED, THREADS, Predictor, algorithms, tree
from policy import matched_pairs
from response import diameters
from samples import MOVES


class Reference:
    def __init__(self, original, model):
        self.original, self.model = original, model

    def score(self, state, ratio, value):
        return self.model.predict(with_action(self.original.loc[state.index], ratio))


def action_frame(state, v):
    # 一个动作只由整数修正值决定，训练与假想动作应用同一变换。
    return state.assign(stroke=v, effective=2*v/state.df.to_numpy())


class Direct:
    def __init__(self, state, a):
        self.model = tree().fit(action_frame(state, a.value.to_numpy()), a.y)

    def score(self, state, ratio, value):
        return self.model.predict_proba(action_frame(state, value))[:, 1]


class TwoRisks:
    """把复测最差方向与原方向相同、反向的超差分开学习。"""
    def __init__(self, state, a):
        data = action_frame(state, a.value.to_numpy())
        self.models = []
        for target, sign in zip(split_failures(state, a), [-1, 1]):
            constraints = [0]*state.shape[1] + [sign, sign]
            model = tree().set_params(monotone_constraints=constraints, num_leaves=12)
            self.models.append(model.fit(data, target.astype(int)))

    def components(self, state, v):
        data = action_frame(state, v)
        return [m.predict_proba(data)[:, 1] for m in self.models]

    def score(self, state, ratio, value):
        low, high = self.components(state, value)
        return 1 - low - high


class RiskSlope:
    """把同向/反向风险的差当成局部斜率，检验换动作的方向，避开近邻档的树模型平台。"""
    def __init__(self, risks):
        self.risks = risks

    def score(self, state, ratio, value):
        # 上一方法在统一参考点估计两类风险，倾斜对数几率模拟局部风险变化。
        anchor = np.floor(state.df.to_numpy()*1.8)
        low, high = self.risks.components(state, anchor)
        delta = (value-anchor) * 0.12
        weak = expit(logit(np.clip(low, 0.001, 0.999))-delta)
        flip = expit(logit(np.clip(high, 0.001, 0.999))+delta)
        return 1 - weak - flip


class IntervalForest:
    """用六方向共同允许的动作区间构造代理目标，评估时只用真实首推结果。"""
    grid = np.arange(0.0, 9.01, 0.05)

    def __init__(self, state, a):
        left, right = projected_intervals(diameters(state), a[MOVES].to_numpy(),
                                          a.value.to_numpy())
        v = state.df.to_numpy()[:, None] * self.grid / 2
        feasible = (v >= left[:, None] - 1e-8) & (v <= right[:, None] + 1e-8)
        self.model = ExtraTreesRegressor(n_estimators=90, min_samples_leaf=25,
                                         random_state=SEED, max_features=0.5, n_jobs=THREADS)
        self.model.fit(state, feasible.astype(np.float32))

    def score(self, state, ratio, value):
        curves = self.model.predict(state)
        ix = np.clip(2*value/state.df.to_numpy()/0.05, 0, len(self.grid)-1)
        k = np.floor(ix).astype(int)
        rows = np.arange(len(state))
        return curves[rows, k]*(1-ix+k) + curves[rows, np.ceil(ix).astype(int)]*(ix-k)


class PairedLogit:
    """同点同差值的异动作、异结果训练对。用二次效用之差拟合动作偏好。"""
    cols = ["df", "cos", "sin", "diff3", "sides", "skew", "shape_error", "average",
            "weak_minus_flip", "gain", "median_gain", "peak_gap"]

    def __init__(self, state, a):
        self.scaler = StandardScaler().fit(state[self.cols])
        i, j = matched_pairs(a).T
        ok = a.y.loc[i].to_numpy() != a.y.loc[j].to_numpy()
        i, j = i[ok], j[ok]
        self.model = None
        self.n_pairs = len(i)
        if len(i) < 25:
            return
        win = a.y.loc[i].to_numpy()
        diff = self.design(state.loc[i], a.value.loc[i].to_numpy())
        diff -= self.design(state.loc[i], a.value.loc[j].to_numpy())
        self.model = LogisticRegression(C=.08, fit_intercept=False)
        self.model.fit(np.vstack([diff, -diff]), np.r_[win, 1-win])

    def design(self, state, value):
        u = (2*value/state.df.to_numpy() - 3.8) / 0.5
        z = np.clip(self.scaler.transform(state[self.cols]), -3, 3)
        return np.column_stack([u, u**2, z*u[:, None]])

    def score(self, state, ratio, value):
        if self.model is None:
            return np.zeros(len(state))
        return self.model.decision_function(self.design(state, value))


PAST = [f"past_move{k}" for k in range(6)]


def projected_margin(state, gain, value):
    expected = diameters(state) + value[:, None]*gain
    return 16 - np.abs(expected).max(axis=1)


class RecentResponse:
    """同一点在中段最近 30 颗的单位修正值响应向量中位数。"""
    def score(self, state, ratio, value):
        return projected_margin(state, state[PAST].to_numpy(), value)


class ShapeResponse:
    """从几何和近期状态预测单位修正值响应，假定小范围调整时响应近似线性。"""
    def __init__(self, state, a):
        target = a[MOVES].to_numpy() / a.value.to_numpy()[:, None]
        self.model = ExtraTreesRegressor(n_estimators=120, min_samples_leaf=18,
                                         max_features=.65, n_jobs=THREADS, random_state=SEED)
        self.model.fit(state, np.clip(target, -2, 2))

    def score(self, state, ratio, value):
        return projected_margin(state, self.model.predict(state), value)


class SharedRisk:
    """合并相邻偏差档的超差信息，增加对反向超差的观察。"""
    def __init__(self, state, a):
        self.risks = TwoRisks(state, a)

    def score(self, state, ratio, value):
        weak, flip = self.risks.components(state, value)
        return 1 - weak - flip


class LocalTilt:
    """历史同点方向偏差和推少/过推预测合并，用于近档比较。"""
    def __init__(self, risks):
        self.risks = risks

    def score(self, state, ratio, value):
        v0 = np.floor(state.df.to_numpy()*1.8)
        weak, flip = self.risks.components(state, v0)
        prior = (state.weak_minus_flip * state.count30/(state.count30+15)).to_numpy()
        shift = (value-v0)/10
        return (weak-flip+prior)*shift - .10*shift**2


def compare_models(a, original, state, split, decisions_only=False):
    for name, cols, clf in algorithms([], list(original.columns)):
        if name in {"LightGBM", "ExtraTrees"}:
            base = Predictor(cols, clf).fit(original, a, split["train"], split["cal"])
            yield "V1_" + name, Reference(original, base)
    train = split["train"] & a.df.between(26, 50)
    s, b = state.loc[train], a.loc[train]
    yield "MidBoost", Direct(s, b)
    if not decisions_only:
        risks = TwoRisks(s, b)
        yield "TwoRisks", risks
        yield "RiskSlope", RiskSlope(risks)
        yield "IntervalForest", IntervalForest(s, b)
        yield "PairedLogit", PairedLogit(s, b)
        yield "RecentResponse", RecentResponse()
    recent_train = (split["train"] | split["cal"]) & a.df.between(26, 50)
    yield "ShapeResponse", ShapeResponse(state.loc[recent_train], a.loc[recent_train])
    shared = (split["train"] | split["cal"]) & a.df.between(17, 60)
    pooled = SharedRisk(state.loc[shared], a.loc[shared])
    yield "SharedRisk", pooled
    yield "LocalTilt", LocalTilt(pooled.risks)
    calibration = a.loc[split["cal"] & a.df.between(26, 50)]
    transfer = Transfer.fit(b, calibration, state)
    yield "Transfer", transfer
    if not decisions_only:
        yield "CentralMargin", CentralMargin(transfer)
