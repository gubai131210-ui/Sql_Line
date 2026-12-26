"""分推次观察性比较。每次只给前件初测状态换动作，不把后件过程当成前件真实结果。"""
from collections import defaultdict

import numpy as np
import pandas as pd
from sklearn.metrics import roc_auc_score

from cycle_models import ALL, CLASSIFY, COMBINATIONS, POLICIES, score_set
from cycle_rules import current
from cycle_samples import Z
from samples import LIMIT, command


def matched(a, hours=24):
    pools, pairs = defaultdict(list), []
    for i, item in enumerate(a.itertuples(index=False)):
        key = (item.factory, item.pos, item.step, item.df, item.direction)
        pool = pools[key]
        while pool and item.time - a.time.iat[pool[0]] > pd.Timedelta(hours=hours):
            pool.pop(0)
        j = next((j for j in reversed(pool) if a.value.iat[j] != item.value), None)
        if j is None:
            pool.append(i)
        else:
            pairs.append((j, i))
            pool.remove(j)
    return np.asarray(pairs, dtype=int).reshape(-1, 2).T


def pair_table(bank, models, a, opts, scores):
    i, j = matched(a)
    pre, later = a.iloc[i], a.iloc[j]
    extra = score_set(bank, models, current(a), i, later.ratio.to_numpy(), later.value.to_numpy())
    df = pd.DataFrame(dict(i=i, j=j, case_no=pre.case_no.to_numpy(), other=later.case_no.to_numpy(),
                           step=pre.step.to_numpy(), direction=pre.direction.to_numpy(),
                           day=pre.time.dt.normalize().to_numpy(), y0=pre.y.to_numpy(), y1=later.y.to_numpy(),
                           v0=pre.value.to_numpy(), v1=later.value.to_numpy()))
    avail = pd.MultiIndex.from_arrays([opts.row, opts.value])
    df["supported"] = pd.MultiIndex.from_arrays([i, df.v1]).isin(avail)
    df["near"] = (df.v0-df.v1).abs()*100 <= 15*df.v0
    df["rms"] = np.sqrt(np.mean((pre[Z].to_numpy()-later[Z].to_numpy())**2, axis=1))
    for method in ALL:
        diff = extra[method]-scores[method][opts.base[i]]
        df[method] = np.where(np.abs(diff) < 1e-8, 0, np.sign(diff))
    return df


def ordering(pairs):
    for section, flag in [("all", pairs.step > 0), ("near", pairs.near),
                          ("available", pairs.supported), ("shape", pairs.rms <= 4)]:
        for step, present in [("first", pairs.step == 1), ("later", pairs.step > 1),
                              ("2", pairs.step == 2), ("3-4", pairs.step > 2)]:
            block = pairs[flag & present]
            subset = block[block.y0 != block.y1]
            if not len(block):
                continue
            result = subset.y1-subset.y0
            for method in ALL:
                success = (1+result*subset[method])/2
                yield dict(method=method, group=step, subset=section, total=len(block),
                           n=len(subset), days=subset.day.nunique(), wins=success.sum(),
                           ties=int((subset[method]==0).sum()), score=success.mean())


def forecast(a, opts, scores):
    for step, group in a.groupby("step"):
        mask = opts.base[group.index]
        for method in CLASSIFY + ["lookup"]:
            p = scores[method][mask]
            yield dict(method=method, step=step, n=len(p), observed=group.y.mean(),
                       predicted=p.mean(), brier=np.mean((group.y-p)**2),
                       auc=roc_auc_score(group.y, p) if group.y.nunique() > 1 else np.nan)


def score_policy(a, opts, selected):
    # 每条记录假设此前仍使用原有动作；另记该策略第一次想改变的位置。
    report = a[["case_no", "step", "ratio", "value"]].copy()
    report["alternatives"] = np.bincount(opts.row, minlength=len(a))-1
    for method in POLICIES:
        ids = selected[method]
        report[method] = opts.value[ids]
        report[method+"_ratio"] = opts.ratio[ids]/100
    for method, (field, later) in COMBINATIONS.items():
        if field not in a:
            continue
        ratios = np.where(a.step==1, a[field], opts.ratio[selected[later]]).astype(int)
        report[method] = command(a.df.to_numpy(int), ratios)
        report[method+"_ratio"] = ratios/100
    report["ratio"] /= 100
    return report


def policy_stats(a, report, pairs):
    for method in POLICIES + [k for k in COMBINATIONS if k in report]:
        decision = report[method]
        modified = decision != a.value
        events = a.loc[modified].groupby("case_no").step.min()
        first_changed = a.case_no.map(events) == a.step
        matches = pairs[(decision.iloc[pairs.i].to_numpy() == pairs.v1)]
        for step, items in a.groupby("step"):
            ids = items.index
            same = matches[matches.step == step]
            diff = same.y1-same.y0
            supported = int((report.alternatives[ids] > 0).sum())
            if step == 1 and method in COMBINATIONS:
                supported = None
            yield dict(step=step, method=method, n=len(ids), supported=supported,
                       changed=int(modified[ids].sum()), earliest=int(first_changed[ids].sum()),
                       higher=int((decision[ids]>a.value[ids]).sum()), lower=int((decision[ids]<a.value[ids]).sum()),
                       originally_ok=int((modified[ids] & items.y.eq(1)).sum()),
                       matches=len(same), fail_pass=int((diff>0).sum()), pass_fail=int((diff<0).sum()))


def summarize_steps(a):
    for by in [["step"], ["step", "direction"], ["month", "step"], ["step", "response"]]:
        for key, q in a.groupby(by):
            known = q[q.known]
            yield dict(by="/".join(by), **dict(zip(by, key)), n=len(q), known=len(known),
                       passed=int(known.y.sum()), pass_rate=known.y.mean(), clean=int(q.clean.sum()),
                       median_seconds=q.gap.median(), delayed=int(q.delayed.sum()), median_df=q.df.median()/100,
                       median_ratio=q.ratio.median()/100, median_gain=q.gain.median(),
                       stalled=int((known.post >= known.df-1).sum()),
                       reversed=int((known.residual < -LIMIT).sum()),
                       other=int((known.outcome == "other_diameter").sum()))


def feedback_type(s):
    return np.select([s.step == 1, s.direction == "opposite", s["drop"] <= 1, s["drop"] >= 8],
                     ["first", "opposite", "no_progress", "large_drop"], default="partial")
