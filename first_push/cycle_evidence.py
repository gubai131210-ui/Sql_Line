"""只在决策完成后使用已执行结果，检查分档边界、近时配对和不同时间窗的覆盖。"""
import json

import numpy as np
import pandas as pd

from cycle_close import NEAR
from cycle_samples import aligned
from cycle_window import LIVE
from dose_features import DIMS
from dose_report import read_table, records
from dose_sensitivity import ForwardMatches
from samples import command
from source import POINTS

EXTERNAL = ["recent", "benefit", "strict", "priority"]
CUTS = [24, 25, 26, 49, 50, 51]


def measurements(file):
    a = read_table(file, "decisions").sort_values(["measured", "case_no"])
    a.index = a.case_no-1
    a.index.name = "row"
    a["time"] = pd.to_datetime(a.measured, format="mixed")
    a["day"] = a.time.dt.normalize()
    a["df"] = np.rint(a.df*100).astype(int)
    a["y"] = a.observed_at_original.astype(int)
    p = np.rint(a[POINTS].to_numpy()*100)
    z = aligned(p, a.pos.to_numpy(int))
    if not a.index.is_unique or not np.array_equal(a.df,z[:,0]):
        raise ValueError("首推编号或十二点方向不一致")
    state = pd.DataFrame(z,columns=DIMS,index=a.index)
    state["average"] = p.mean(axis=1)
    return a, state


def boundary_pairs(a, state, left):
    """左、右相差 0.01。每日每厂别每点号内按形状和时间无放回配对。"""
    groups = a[a.df.isin([left, left+1])].groupby(["day", "factory", "pos"])
    for (day, _, _), group in groups:
        i = group.index[group.df == left].to_numpy()
        j = group.index[group.df == left+1].to_numpy()
        if not len(i) or not len(j):
            continue
        x = state.loc[i, DIMS].to_numpy()
        y = state.loc[j, DIMS].to_numpy()
        rms = np.sqrt(np.mean((x[:, None]-y)**2, axis=2))
        p = np.abs(state.average.loc[i].to_numpy()[:,None]-state.average.loc[j].to_numpy())
        gap = np.abs(a.time.loc[i].to_numpy()[:,None]-a.time.loc[j].to_numpy()) / np.timedelta64(1,"h")
        ok = (p <= 3+1e-8) & (rms <= 4)
        u, v = np.nonzero(ok)
        order = np.argsort(rms[u,v]/4+gap[u,v]/24, kind="stable")
        used = set()
        for k in order:
            l, r = i[u[k]], j[v[k]]
            if l in used or r in used:
                continue
            used.update([l,r])
            yield dict(day=day, month=a.month.loc[l], left=left, rms=rms[u[k],v[k]]/100,
                       hours=gap[u[k],v[k]], case0=int(l+1), case1=int(r+1),
                       v0=a.value.loc[l], v1=a.value.loc[r],
                       outcome0=a.actual_outcome.loc[l], outcome1=a.actual_outcome.loc[r])


def boundary_stats(pairs):
    for (month, left), g in pairs.groupby(["month","left"]):
        senses = [("all", np.ones(len(g),bool)), ("drop", g.v1<=g.v0-10)]
        for subset, chosen in senses:
            data = g[chosen]
            if data.empty:
                continue
            row = dict(month=month, left=left, subset=subset, n=len(data), days=data.day.nunique(),
                       hours=data.hours.median(), rms=data.rms.mean(), v0=data.v0.mean(), v1=data.v1.mean())
            for key in ("pass", "reverse_side", "same_side", "other_diameter"):
                for j in [0,1]:
                    row[key+str(j)] = int((data["outcome"+str(j)]==key).sum())
            yield row


def action_summary(first, methods):
    for (part, month), g in first.groupby(["part","month"]):
        for key in methods:
            ratio = g[key+"_ratio"]
            delta = command(np.rint(g.df*100).astype(int),np.rint(ratio*100).astype(int))-g.value
            changed = g.loc[delta!=0]
            far = changed.live20_far if key=="live20" and "live20_far" in changed else None
            yield dict(part=part, month=month, method=key, n=len(g), changed=len(changed),
                       mostly_far=int((far>.5).sum()) if far is not None else None,
                       higher=int((delta>0).sum()), lower=int((delta<0).sum()),
                       originally_ok=int(changed.y.sum()), originally_ng=len(changed)-int(changed.y.sum()),
                       same=int(changed.outcome.eq("same_side").sum()),
                       reversed=int(changed.outcome.eq("reverse_side").sum()),
                       other=int(changed.outcome.eq("other_diameter").sum()),
                       median_change=delta[delta!=0].median())


def follow_cases(first, methods, a, state):
    for (part,month), group in first.groupby(["part", "month"]):
        rows = a.loc[group.case_no.to_numpy()-1].sort_values("time", kind="stable")
        matcher = ForwardMatches(rows, state)
        for key in methods:
            ratio = np.rint(group[key+"_ratio"]*100).astype(int)
            values = command(np.rint(group.df*100).astype(int), ratio)
            actions = pd.DataFrame(dict(chosen_value=values.to_numpy()), index=group.case_no.to_numpy()-1)
            for match in matcher.with_controls(actions):
                yield dict(part=part,month=month,method=key, **match)


def add_follow(summary, matches):
    for key in ["pairs","only_new","only_old","triples","only_new3","only_control"]:
        summary[key] = 0
    if matches.empty:
        return
    for (part, month, method), g in matches.groupby(["part","month","method"]):
        idx = (summary.part==part) & (summary.month==month) & (summary.method==method)
        ctr = g.control_y if "control_y" in g else pd.Series(np.nan, index=g.index)
        result = dict(pairs=len(g), only_new=(g.other_y>g.y).sum(), only_old=(g.other_y<g.y).sum(),
                      triples=ctr.count(), only_new3=(g.other_y>ctr).sum(), only_control=(g.other_y<ctr).sum())
        for field, value in result.items():
            summary.loc[idx,field] = int(value)


def all_first(folder):
    first = read_table(folder,"first_actions")
    if (folder/"extra_first.csv").exists():
        extra = read_table(folder,"extra_first")
        if set(extra.case_no) != set(first.case_no):
            raise ValueError("近指令窗口和主回放样本不一致")
        first = first.merge(extra,on="case_no",how="left",validate="one_to_one")
    return first


def evidence(folder, source):
    first = all_first(folder)
    methods = [k for k in LIVE+NEAR+EXTERNAL if k+"_ratio" in first]
    summary = pd.DataFrame(action_summary(first,methods))
    boundaries = pd.DataFrame()
    if source is not None:
        meta = json.loads((source/"snapshot.json").read_text(encoding="utf-8"))
        info = json.loads((folder/"cycle_snapshot.json").read_text(encoding="utf-8"))
        if info["max_id"]!=meta["max_id"]:
            raise ValueError("跨阶段快照上限不一致")
        a, state = measurements(source)
        reference = a.loc[first.case_no.to_numpy()-1]
        if not np.array_equal(first.value,reference.value) or not np.array_equal(first.y, reference.y):
            raise ValueError("首推候选和原指令记录不一致")
        pairs = pd.DataFrame(item for k in CUTS for item in boundary_pairs(a,state,k))
        if len(pairs):
            boundaries = pd.DataFrame(boundary_stats(pairs))
        matches = pd.DataFrame(follow_cases(first,methods,a,state))
        add_follow(summary,matches)
        matches.to_csv(folder/"action_matches.csv", index=False, float_format="%.8f")
        pairs.to_csv(folder/"boundary_pairs.csv", index=False, float_format="%.8f")
        boundaries.to_csv(folder/"boundary_summary.csv", index=False, float_format="%.8f")
    summary.to_csv(folder/"action_summary.csv", index=False, float_format="%.8f")
    return dict(boundaries=records(boundaries), actions=records(summary))
