"""局部线性响应假设的独立对照。预测的是六对直径共同满足规格的比例。"""
import numpy as np
from scipy.spatial import cKDTree

from samples import LIMIT


def diameters(x):
    return x[["df", "diff1", "diff2", "diff3", "diff4", "diff5"]].to_numpy(float)


def coordinates(x):
    # 邻近度的量纲由工程量分辨率指定，不使用任何复测值。
    return np.column_stack([
        diameters(x) / 8, x["cos"] * 2, x["sin"] * 2, x.factory46 * 4,
        x.ratio / 150, x.gain.clip(-1, 2) * 3, x.ewma * 2, x.shape_error / 8,
    ])


class ResponseKNN:
    def fit(self, x, moves):
        self.tree = cKDTree(coordinates(x))
        self.k = min(len(x), 64)
        self.per_unit = moves.to_numpy(float) / x.value.to_numpy()[:, None]
        return self

    def predict_proba(self, x):
        dist, ids = self.tree.query(coordinates(x), k=list(range(1, self.k+1)), workers=2)
        # 假设近邻在局部范围内每单位修正值的响应可迁移，必须以真实首推结果检验。
        projected = diameters(x)[:, None, :] + self.per_unit[ids] * x.value.to_numpy()[:, None, None]
        passed = np.abs(projected).max(axis=2) <= LIMIT + 1e-8
        weight = 1 / (0.25 + dist**2)
        p = (weight * passed).sum(axis=1) / weight.sum(axis=1)
        return np.column_stack([1-p, p])
