"""只考察建议改变的产品。复推使用完全相同的受限近邻，比较首推改档和不改档。"""
import argparse
import json

import numpy as np
import pandas as pd
from threadpoolctl import threadpool_limits

from cycle_replay import cutoff, history_before
from cycle_rules import Bank
from cycle_samples import MAX_PUSH, main_rows, make_cycles
from cycle_sim import ENGINES, Trial, supported_factories
from cycle_single import NeighborOnly
from dose_replay import run_folder, write_table
from dose_report import read_table
from evaluate import FOLDS
from models import SEED
from source import load_records


def subsets(chosen):
    same = np.isclose(chosen.alt_share,chosen.base_share,atol=1e-8,rtol=0)
    if (chosen.alt_share<chosen.base_share-1e-8).any():
        raise ValueError("近指令规则不能降低历史达标占比")
    return dict(all=np.ones(len(same),bool), unchanged=same, increased=~same,
                zero=same & (chosen.alt_share.to_numpy()==0), over=chosen.alt_peak.to_numpy()>.16)


def selected_trial(raw, bank, choices, repeats):
    usable = supported_factories(raw, bank)
    first = usable[usable.step==1].sort_values("case_no")
    changed = first.case_no.isin(choices.index).to_numpy()
    block = usable.loc[usable.case_no.isin(first.loc[changed,"case_no"])].copy()
    if block.empty:
        return None
    block["close20_ratio"] = np.rint(block.case_no.map(choices.alt)*100).astype(int)
    trial = Trial(block,bank,NeighborOnly(bank),repeats)
    # 保持与主回放相同的产品顺序和随机抽样。删掉两边首推完全相同的工件以加快计算。
    full = np.random.default_rng(SEED).random((len(first)*repeats,MAX_PUSH))
    trial.random = full[np.repeat(changed,repeats)]
    if not np.array_equal(trial.first.case_no,first.loc[changed,"case_no"]):
        raise ValueError("配对样本编号未按原顺序排列")
    return trial


def conditional_outcomes(got, control, subset, repeats):
    mask = np.repeat(subset,repeats)
    a,b = got[mask],control[mask]
    result = dict(products=int(np.sum(subset)),repeats=repeats)
    for k in range(1,6):
        passed = (a>0)&(a<=k)
        reference = (b>0)&(b<=k)
        result[f"gained{k}"] = int((passed&~reference).sum())/repeats
        result[f"lost{k}"] = int((reference&~passed).sum())/repeats
        result[f"net{k}"] = result[f"gained{k}"]-result[f"lost{k}"]
    result["saved_pushes"] = float(np.sum(np.where(b==0,5,b)-np.where(a==0,5,a))/repeats)
    return result


def compare_actions(trial, choices, references):
    picked = choices.loc[trial.first.case_no]
    for engine in ENGINES:
        chosen,change = trial.run("close20_guard",engine)
        if not (change["switch"]==1).all():
            raise ValueError("只应纳入首推有变化的产品")
        # 对照首推保留已执行指令，从第二推起两边都按新轨迹复测，使用同一个复推规则。
        control,_ = trial.run("guard_knn",engine,cut=change["switch"])
        for key,flag in subsets(picked).items():
            row = conditional_outcomes(chosen,control,flag,trial.repeats)
            ref = references[references.engine==engine]
            if key=="all" and (len(ref)!=1 or
                    round(row["gained1"]*trial.repeats)!=ref.first_new.iloc[0] or
                    round(row["lost1"]*trial.repeats)!=ref.first_lost.iloc[0]):
                raise ValueError("两个脚本对首推转归的计算不一致")
            yield dict(engine=engine,subset=key,**row)


def replay(folder, a):
    extra = read_table(folder,"extra_simulation")
    reference = extra[extra.method=="close20_guard"]
    choices = read_table(folder,"close_candidates")
    selected = choices[choices.chosen].set_index("case_no",verify_integrity=True)
    main = a[main_rows(a)]
    for month in FOLDS:
        r = reference[reference.month==month]
        if r.empty:
            continue
        bank = Bank(history_before(a,cutoff(month,"test")))
        trial = selected_trial(main[main.month==month],bank,selected,int(r.repeats.iloc[0]))
        if trial is None:
            continue
        for row in compare_actions(trial,selected,r):
            yield dict(month=month,**row)


def main():
    arg=argparse.ArgumentParser(description=__doc__)
    arg.add_argument("--out",default="cycles")
    folder=run_folder(arg.parse_args().out)
    info=json.loads((folder/"cycle_snapshot.json").read_text(encoding="utf-8"))
    _,raw=load_records(info["max_id"],full_trace=True)
    a,_=make_cycles(raw)
    del raw
    with threadpool_limits(limits=1):
        result=pd.DataFrame(replay(folder,a))
    write_table(result,folder/"first_ablation.csv")
    print("checked",len(result),"groups with identical feedback")


if __name__=="__main__":
    main()
