"""逐颗更新的首推规则。只用当前初测与先前已经完成的历史首推。"""
from collections import defaultdict

import numpy as np
import pandas as pd

from cycle_samples import Z
from dose_features import DIMS, supported_set
from dose_support import SupportIndex, comparable
from samples import LIMIT, MOVES

# (最大追溯小时数, 最多颗数, 最少颗数)。不同窗口使用相同的候选和选值规则。
WINDOWS = {"hour": (1, 64, 4), "live20": (14*24, 20, 10), "live50": (14*24, 50, 20)}
LIVE = [*WINDOWS, "cautious20", "together"]
HOUR = 3600 * 10**9
FIRST_FIELDS = ["time", "end", "factory", "pos", "df", "ratio", "value", "clean", "average", *Z, *MOVES]


def window_options(first, select):
    """动作可用性按整日冻结。相似度只使用推动前的量测，响应单独按完成时刻更新。"""
    options = supported_set(first, select)
    if options.empty:
        return options
    state = first[Z + ["average"]].rename(columns=dict(zip(Z, DIMS)))
    SupportIndex(first, state).attach(options)
    return options[comparable(options)].copy()


class WindowHistory:
    def __init__(self, first):
        # 单独保留 [开始、结束) 时间，不按数据行号推断是否已经复测。
        self.start = first.time.to_numpy(dtype="datetime64[ns]").astype("int64")
        self.end = first.end.to_numpy(dtype="datetime64[ns]").astype("int64")
        self.z, self.mean = first[Z].to_numpy(), first.average.to_numpy()
        self.group = list(zip(first.factory, first.pos))
        self.gain = -first[MOVES].to_numpy()/first.value.to_numpy()[:, None]
        ids = defaultdict(list)
        clean = first.clean.to_numpy(bool)
        for i in np.argsort(self.end, kind="stable"):
            if clean[i] and 26 <= self.z[i, 0] <= 50:
                ids[self.group[i]].append(i)
        self.pools = {k: (self.end[j], np.asarray(j)) for k, j in ids.items()}

    def completed(self, i):
        """同厂、同推点，初差相差最多 0.08，平均读数相差最多 0.03。"""
        if self.group[i] not in self.pools:
            return np.array([], dtype=int)
        times, ids = self.pools[self.group[i]]
        now = self.start[i]
        left, right = np.searchsorted(times, [now-14*24*HOUR, now], side="left")
        ids = ids[left:right]
        match = np.abs(self.z[ids, 0]-self.z[i, 0]) <= 8
        match &= np.abs(self.mean[ids]-self.mean[i]) <= 3+1e-8
        return ids[match]

    def compare(self, i, values):
        pool = self.completed(i)
        result = {}
        for name, (hours, limit, minimum) in WINDOWS.items():
            ids = pool[self.end[pool] >= self.start[i]-hours*HOUR][-limit:]
            result[name] = score_window(self.z[i], self.gain[ids], values, minimum)
        return result


def score_window(z, gains, values, minimum):
    """比较尽量小的达标档。保留足够余量后停止加大，未能达到时优先降低最差残差。"""
    out = dict(n=len(gains), index=0, cautious=0, peak=None, reverse=None, pass_fraction=None, unit=None)
    if len(gains) < minimum:
        return out
    median = np.median(gains, axis=0)
    peak = np.abs(z - values[:, None]*median).max(axis=1)
    residuals = z - values[:, None, None]*gains
    rev = (residuals[:, :, 0] < -LIMIT-1e-8).mean(axis=1)
    success = (np.abs(residuals).max(axis=2) <= LIMIT+1e-8).mean(axis=1)
    # 0.14 仅作选档目标。无法同时满足六径时不因主径变好而忽略其余五径。
    improvement = np.maximum(peak[0]-14., 0.) - np.maximum(peak-14., 0.)
    keep = (improvement >= .5-1e-8) & (rev <= .05) & (success >= success[0]-1e-8)
    delta = np.abs(values-values[0])
    # 相同收益优先小步，绝不按位置挑出一个虚假的备选。
    best = np.lexsort((delta, -np.where(keep, improvement, 0.)))[0]
    strict = keep & (success >= success[0]+.05-1e-8) & (delta >= 3)
    second = np.lexsort((delta, -np.where(strict, improvement, 0.)))[0]
    return dict(n=len(gains), index=int(best), cautious=int(second), peak=peak, reverse=rev,
                pass_fraction=success, unit=median)


def choose_windows(result):
    short, long = result["live20"], result["live50"]
    idx = short["index"]
    agree = idx if idx == long["index"] else 0
    return {**{k: item["index"] for k, item in result.items()},
            "cautious20": short["cautious"], "together": agree}


def measure_options(frame, index, row, group):
    now = frame.loc[row]
    values = np.r_[now.value, group.proposed.to_numpy(int)].astype(int)
    ratios = np.r_[now.ratio, group.alt.to_numpy(int)].astype(int)
    scores = index.compare(row, values)
    pick = choose_windows(scores)
    return ratios, values, scores, pick


def estimated_first(first, active):
    """输出的每个比例都由当前工件初测和严格在先的记录决定。"""
    if not first.index.equals(pd.RangeIndex(len(first))):
        raise ValueError("首推记录须按位置编号")
    output = pd.DataFrame(index=first.index[active])
    for key in LIVE:
        output[key+"_ratio"] = first.ratio.reindex(output.index).astype(int)
    for key in WINDOWS:
        output[key+"_n"] = 0
    output["live_options"] = 0
    opts = window_options(first, active)
    if opts.empty:
        return output
    history = WindowHistory(first)
    data = []
    for i, group in opts.groupby("row", sort=False):
        ratios, _, scores, picked = measure_options(first, history, i, group)
        data.append([i, *[ratios[picked[k]] for k in LIVE],
                     *[scores[k]["n"] for k in WINDOWS], len(group)])
    updates = pd.DataFrame(data, columns=["row", *output.columns]).set_index("row")
    output.loc[updates.index] = updates.to_numpy()
    return output


def add_windows(steps):
    first = steps[steps.step==1].copy()
    info = first[FIRST_FIELDS].reset_index(drop=True)
    active = first.part.isin(["test", "valid", "check"]) & first.df.between(26, 50)
    output = estimated_first(info, active.to_numpy())
    steps.loc[first.index[output.index], output.columns] = output.to_numpy()
