"""对刚性差异、增量方向及取整做首推压力测试。单独评价实际执行动作下的近期响应预测。"""
import argparse
import hashlib
import json

import numpy as np
import pandas as pd

from cycle_close import NEAR
from cycle_evidence import EXTERNAL, all_first
from cycle_samples import Z, aligned
from cycle_sim import nearest_int
from cycle_window import HOUR, LIVE, WINDOWS, WindowHistory
from dose_projection import COS, SIN
from dose_replay import run_folder, write_table
from dose_report import read_table
from samples import LIMIT, MOVES, build_samples, command
from source import POINTS, load_records

RULES = [*LIVE, *NEAR, *EXTERNAL, "larger", "next_up", "six_recent", "six_median",
         "intervals", "knn", "cat", "combined", "restrained", "dual"]
EXTRA = {"last5": (14*24, 5, 5), "last10": (14*24, 10, 10), "last100": (14*24, 100, 20)}
BENCHMARKS = {**WINDOWS, **EXTRA, "half_day": (14*24, 100, 20)}


def measured(source):
    meta = json.loads((source/"snapshot.json").read_text(encoding="utf-8"))
    high, rows = load_records(meta["max_id"])
    a, _ = build_samples(rows)
    sig = pd.util.hash_pandas_object(a, index=False).to_numpy().tobytes()
    if high != meta["max_id"] or hashlib.sha256(sig).hexdigest() != meta["data_sha256"]:
        raise ValueError("压力测试必须和首推研究共用同一批数据")
    a["clean"] = a.gap.between(10, 30)
    a["average"] = a[POINTS].mean(axis=1)
    a[Z] = aligned(a[POINTS].to_numpy(float), a.pos.to_numpy(int))
    return a


def window_score(history, i, v):
    """对同一批历史的单位响应向量按当前指令缩放。仅评分原动作，后续才与实绩比较。"""
    pool = history.completed(i)[-100:]
    age = (history.start[i]-history.end[pool])/HOUR
    p = history.z[i]-history.gain[pool]*v
    ok = (np.abs(p).max(axis=1) <= LIMIT+1e-8).astype(float)
    valid = {"common": len(pool)>=20, "with_hour": len(pool)>=20 and (age<=1).sum()>=4}
    for key, (hours,k,minimum) in BENCHMARKS.items():
        ids = np.flatnonzero(age<=hours)[-k:]
        if len(ids) < minimum:
            valid[key] = np.nan
        elif key=="half_day":
            w = np.exp(-np.log(2)*age[ids]/12)
            valid[key] = float(np.average(ok[ids],weights=w))
        else:
            valid[key] = float(ok[ids].mean())
    return valid


def forecast_windows(a, first):
    history = WindowHistory(a)
    indices = first.case_no.to_numpy()-1
    values = a.value.to_numpy()
    estimates = pd.DataFrame(window_score(history,i,values[i]) for i in indices)
    estimates["y"] = first.y.to_numpy()
    estimates["month"] = first.month.to_numpy()
    estimates["part"] = first.part.to_numpy()
    for (part, month), g in estimates.groupby(["part","month"]):
        for subset, block in [("available",g),("common",g[g.common]),("with_hour",g[g.with_hour])]:
            for method in BENCHMARKS:
                if method=="hour" and subset=="common":
                    continue
                obs = block.dropna(subset=[method])
                yield dict(part=part, month=month, subset=subset, method=method, n=len(obs), total=len(g),
                           predicted=obs[method].mean(), passed=obs.y.mean(),
                           brier=((obs[method]-obs.y)**2).mean())


def alternative_values(first, shadow):
    actions = pd.DataFrame(index=first.index)
    for method in RULES:
        col = method+"_ratio"
        if col in first:
            ratio = np.rint(first[col]*100).astype(int)
            actions[method] = command(np.rint(first.df*100).astype(int),ratio)
        elif method in shadow:
            actions[method] = shadow[method].reindex(first.index)
    if actions.isna().any().any():
        raise ValueError("压力测试只允许进入过逐步评分的完整行")
    if ((actions.sub(first.value,axis=0).abs()*100).gt(15*first.value,axis=0)).any().any():
        raise ValueError("换档超出研究范围")
    return actions


def perturb(post, moves, ref, delta):
    """变化量按三种物理近似计算，全部使用同一套取整再判定。"""
    scale = (delta/ref)[:,None]
    yield "proportional", post+scale*moves
    # 只响应一半的单件增量，用来观察接近饱和的情形。
    yield "damped", post+.5*scale*moves
    for slope in [.25,.5,.75]:
        for angle in [-15,0,15]:
            theta = np.deg2rad(angle)
            direction = np.cos(theta)*COS+np.sin(theta)*SIN
            yield f"cos_{slope:.2f}_{angle}", post-slope*delta[:,None]*direction


def pressure_metrics(estimate, measured_post):
    after = nearest_int(estimate)
    original_ok = np.max(np.abs(measured_post),axis=1) <= LIMIT
    new_ok = np.max(np.abs(after),axis=1) <= LIMIT
    new_reverse = (after[:,0] < -LIMIT) & (measured_post[:,0] >= -LIMIT)
    return dict(gained=int((new_ok & ~original_ok).sum()), lost=int((~new_ok & original_ok).sum()),
                net=int(new_ok.sum()-original_ok.sum()), new_reverse=int(new_reverse.sum()),
                more_severe=int((np.abs(after).max(axis=1)>np.abs(measured_post).max(axis=1)+2).sum()))


def stress(a, first, shadow):
    actions = alternative_values(first,shadow)
    for (part,month), block in first.groupby(["part","month"]):
        rows = a.loc[block.index]
        moves = rows[MOVES].to_numpy()
        post = rows[Z].to_numpy()+moves
        ref = rows.value.to_numpy()
        if not np.array_equal(rows.y,np.abs(post).max(axis=1)<=LIMIT):
            raise ValueError("原指令首推标签不一致")
        for method in actions:
            diff = actions.loc[block.index,method].to_numpy()-ref
            change = diff!=0
            for mode, after in perturb(post[change],moves[change],ref[change],diff[change]):
                yield dict(month=month, part=part, method=method, mode=mode, n=len(block),
                           changed=int(change.sum()), original_pass=int(rows.y.sum()),
                           **pressure_metrics(after,post[change]))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", default="cycles")
    parser.add_argument("--first-source",required=True)
    args = parser.parse_args()
    folder, source = run_folder(args.out), run_folder(args.first_source)
    first = all_first(folder)
    first = first[first.clean].copy()
    first.index = first.case_no-1
    shadow = read_table(folder,"shadow")
    shadow = shadow[shadow.step==1].copy()
    shadow.index = shadow.case_no-1
    a = measured(source)
    if not np.array_equal(first.y,a.y.loc[first.index]) or not np.array_equal(first.value,a.value.loc[first.index]):
        raise ValueError("两阶段样本不一致")
    write_table(pd.DataFrame(stress(a,first,shadow)),folder/"stress.csv")
    write_table(pd.DataFrame(forecast_windows(a,first)),folder/"window_forecast.csv")
    print("tested",len(first),"continuous first actions")


if __name__ == "__main__":
    main()
