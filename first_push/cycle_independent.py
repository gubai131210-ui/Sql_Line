"""用实际复推轨迹逐步核对。不调用模拟器的近邻响应库，也不沿假想动作拼接后续实测。"""
import argparse
import json

import numpy as np
import pandas as pd

from cycle_samples import Z, main_rows, make_cycles
from cycle_stress import perturb, pressure_metrics
from dose_replay import run_folder, write_table
from dose_report import read_table
from samples import LIMIT, MOVES
from source import load_records

METHODS = ["original", "larger", "flip_down", "one_step", "steady", "flip_only", "retest",
           "six_median", "intervals", "knn", "guard_knn", "agree_again", "cat",
           "gb_feedback", "combined", "two_step", "restrained"]


def recorded_actions(a, primary, extra):
    keys = ["case_no","step"]
    fields = ["steady","flip_only","guard_knn"]
    shadow = primary[primary.part=="test"].set_index(keys,verify_integrity=True)
    later = extra.set_index(keys,verify_integrity=True)
    actual = a[main_rows(a) & a.clean].set_index(keys,verify_integrity=True)
    for data in [shadow,later]:
        ref = data.reindex(actual.index)
        if len(data)!=len(actual) or not np.array_equal(ref.value,actual.value):
            raise ValueError("逐推次对照和原始轨迹不一致")
    if not np.array_equal(later.y.reindex(actual.index),actual.y):
        raise ValueError("复测标签不一致")
    choices = shadow.join(later[fields])[METHODS]
    step = actual.index.get_level_values("step")
    out = actual[step>1].join(choices)
    if not out.index.get_level_values("step").isin([2,3,4]).all():
        raise ValueError("连续复推检验只允许第 2～4 推")
    if not np.array_equal(out.original,out.value):
        raise ValueError("原动作基线不同")
    return out.reset_index().sort_values(["case_no","step"])


def independent_checks(out):
    for month, g in out.groupby("month"):
        z = g[Z].to_numpy()
        ref = g.value.to_numpy()
        moves = g[MOVES].to_numpy()
        post = z+moves
        if not np.array_equal((np.abs(post).max(axis=1)<=LIMIT),g.y):
            raise ValueError("实测复推标签与六径不符")
        for method in METHODS:
            delta = g[method].to_numpy()-ref
            if (np.abs(delta)*100>ref*15).any():
                raise ValueError("复推动作超出相邻范围")
            for group, eligible in parts(g, delta):
                ix = eligible & (delta!=0)
                for mode, after in perturb(post[ix],moves[ix],ref[ix],delta[ix]):
                    yield dict(month=month, group=group, method=method, mode=mode,
                               n=int(eligible.sum()),changed=int(ix.sum()),old_pass=int(g.y.to_numpy()[ix].sum()),
                               **pressure_metrics(after,post[ix]))


def parts(g, delta):
    first_change = g[delta!=0].drop_duplicates("case_no").index
    yield "first_change", g.index.isin(first_change)
    yield "all", np.ones(len(g),bool)
    for step in [2,3,4]:
        yield str(step), g.step.eq(step).to_numpy()


def matched_checks(out, pairs):
    actual = out.set_index(["case_no","step"],verify_integrity=True)
    selected = pairs[(pairs.part=="test") & pairs.step.between(2,4)].copy()
    for side,key in enumerate(["case_no","other"]):
        idx = pd.MultiIndex.from_arrays([selected[key],selected.step])
        sample = actual.reindex(idx)
        if not np.array_equal(sample.value,selected[f"v{side}"]) or not np.array_equal(sample.y,selected[f"y{side}"]):
            raise ValueError("实绩配对的整数指令或结果不一致")
        if side==0:
            front = sample
    for method in METHODS:
        same = selected[front[method].to_numpy()==selected.v1]
        for group, subset in [("all",same),("shape",same[same.rms<=4])]:
            yield dict(method=method,group=group,matched=len(subset),days=subset.day.nunique(),
                       only_new=int((subset.y1>subset.y0).sum()),only_old=int((subset.y1<subset.y0).sum()),
                       both=int((subset.y1+subset.y0==2).sum()),neither=int((subset.y0+subset.y1==0).sum()))


def main():
    arg=argparse.ArgumentParser(description=__doc__)
    arg.add_argument("--out",default="cycles")
    folder=run_folder(arg.parse_args().out)
    info=json.loads((folder/"cycle_snapshot.json").read_text(encoding="utf-8"))
    _,raw=load_records(info["max_id"],full_trace=True)
    a,_=make_cycles(raw)
    out=recorded_actions(a,read_table(folder,"shadow"),read_table(folder,"extra_shadow"))
    write_table(pd.DataFrame(independent_checks(out)),folder/"later_stress.csv")
    write_table(pd.DataFrame(matched_checks(out,read_table(folder,"pairs"))),folder/"later_matches.csv")
    print("verified",len(out),"continuous retests without sampled future responses")


if __name__=="__main__":
    main()
