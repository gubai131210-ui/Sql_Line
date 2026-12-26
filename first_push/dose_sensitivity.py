"""仅在建议形成之后检查。真实复测作模拟锚点，不参与当颗产品的比例选择。"""
from collections import defaultdict

import numpy as np

from dose_projection import COS, SIN
from dose_recent import SLOPES
from response import diameters
from samples import LIMIT, MOVES


def projected_post(post, change, slope, angle):
    # 输入为百分之一单位。只假设相邻动作带来的增量，未假设整次响应过原点。
    rad = np.deg2rad(angle)
    direction = np.cos(rad)*COS + np.sin(rad)*SIN
    return post - slope * change[:, None]*direction


def simulated_effects(batch, state, policies, month, part):
    a = batch.loc[batch.df.between(26, 50)]
    z = diameters(state.loc[a.index]) + a[MOVES].to_numpy()
    observed = a.y.to_numpy(bool)
    if not np.array_equal((np.abs(z).max(axis=1) <= LIMIT), observed):
        raise ValueError("实测锚点与首推标签不符")
    for method, table in policies.items():
        delta = (table.chosen_value.loc[a.index]-a.value).to_numpy()
        changed = delta != 0
        for slope in SLOPES:
            for angle in [-15, 0, 15]:
                projected = projected_post(z, delta, slope, angle)
                passed = np.max(np.abs(projected), axis=1) <= LIMIT+1e-8
                reverse = (projected[:, 0] < -LIMIT-1e-8) & (z[:, 0] >= -LIMIT)
                yield dict(month=month, part=part, method=method, n=len(a), changed=int(changed.sum()),
                           slope=slope, angle=angle, original_pass=int(observed.sum()),
                           sim_new_pass=int((passed & ~observed).sum()),
                           sim_lost_pass=int((observed & ~passed).sum()),
                           sim_new_reverse=int(reverse.sum()), sim_net=int(passed.sum()-observed.sum()))


class ForwardMatches:
    """检索后续实际执行过候选修正值的近似产品。每项策略、每个时间窗内部独立无放回。"""
    def __init__(self, batch, state):
        a = batch.loc[batch.df.between(26, 50)]
        self.index = a.index
        self.keys = list(zip(a.factory, a.pos, a.df))
        self.value = a.value.to_numpy()
        self.t = a.time.to_numpy(dtype="datetime64[ns]").astype("int64") / 3.6e12
        if (np.diff(self.t) < 0).any():
            raise ValueError("后续实绩比较需要按时间升序")
        self.y = a.y.to_numpy(int)
        self.z, self.p = diameters(state.loc[a.index]), state.loc[a.index, "average"].to_numpy()
        groups = defaultdict(list)
        for i, v in enumerate(self.value):
            groups[self.keys[i], v].append(i)
        self.groups = {k: np.asarray(v) for k, v in groups.items()}

    def match(self, table):
        selected = table.loc[self.index, "chosen_value"].to_numpy()
        used = np.zeros(len(selected), bool)
        for i in np.flatnonzero(selected != self.value):
            if used[i]:
                continue
            ids = self.groups.get((self.keys[i], selected[i]))
            if ids is None:
                continue
            gap = self.t[ids]-self.t[i]
            valid = ((gap > 0) & (gap <= 72+1e-8) & ~used[ids]
                     & (np.abs(self.p[ids]-self.p[i]) <= 3+1e-8))
            ids = ids[valid]
            if not len(ids):
                continue
            dist = np.sqrt(np.mean((self.z[ids]-self.z[i])**2, axis=1))
            joint = dist/4 + (self.t[ids]-self.t[i])/72
            if min(dist) > 4:
                continue
            k = np.argmin(np.where(dist <= 4, joint, np.inf))
            j = ids[k]
            used[[i, j]] = True
            yield dict(case_no=self.index[i]+1, other_case=self.index[j]+1, hours=self.t[j]-self.t[i],
                       rms=dist[k]/100, value=self.value[i], other_value=self.value[j],
                       y=self.y[i], other_y=self.y[j])

    def with_controls(self, table):
        """给已匹配的后件再找一颗仍用原指令的近时产品，检查自然变化。"""
        rows = list(self.match(table))
        used = np.zeros(len(self.index), bool)
        for r in rows:
            used[self.index.get_indexer([r["case_no"]-1, r["other_case"]-1])] = True
        for r in rows:
            i, j = self.index.get_indexer([r["case_no"]-1, r["other_case"]-1])
            ids = self.groups[self.keys[i], self.value[i]]
            after = self.t[ids]-self.t[i]
            same = (after > 0) & (after <= 72+1e-8) & (np.abs(self.t[ids]-self.t[j]) <= 24+1e-8)
            ids = ids[same & ~used[ids] & (np.abs(self.p[ids]-self.p[i]) <= 3+1e-8)]
            rms = np.sqrt(np.mean((self.z[ids]-self.z[i])**2, axis=1))
            if np.any(rms <= 4):
                distance = rms/4 + np.abs(self.t[ids]-self.t[j])/24
                k = np.argmin(np.where(rms <= 4, distance, np.inf))
                c = ids[k]
                used[c] = True
                r.update(control_case=self.index[c]+1, control_y=self.y[c], control_rms=rms[k]/100,
                         control_gap=self.t[c]-self.t[j])
            yield r
