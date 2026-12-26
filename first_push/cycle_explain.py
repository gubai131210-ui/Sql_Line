"""逐档说明为什么建议调整或保留首推。用相同数据重新计算并核对已有选择。"""
import argparse

import numpy as np
import pandas as pd

from cycle_close import NEAR, close_one
from cycle_evidence import all_first
from cycle_stress import measured
from cycle_window import FIRST_FIELDS, WindowHistory, window_options
from dose_replay import run_folder, write_table
from samples import command

TITLES = {
    "case_no":"样本号", "time":"初测时间", "factory":"厂别", "pos":"推点", "df":"最大差", "ratio":"原比例",
    "value":"原修正值", "live_options":"相似备选数", "close20_ratio":"近指令20颗试算比例",
    "estimate":"试算修正值", "conclusion":"离线判断", "close20_n":"被选档参考颗数",
    "decay_ratio":"半日衰减试算比例", "recent_ratio":"近期迁移试算比例", "benefit_ratio":"跨线收益试算比例",
    "clean":"连续首推", "actual":"原比例复测",
}
CONCLUSIONS = {"pass":"合格", "same_side":"同向超差", "reverse_side":"反向超差", "other_diameter":"其他径超差"}


def explain_options(a, main):
    first = a[FIRST_FIELDS].copy()
    first["value"] = first.value.astype(int)
    use = first.index.isin(main.index)
    opts = window_options(first,use)
    counts = opts.groupby("row").size().reindex(main.index,fill_value=0)
    if not np.array_equal(counts,main.live_options):
        raise ValueError("可选动作数量与原回放不同")
    h = WindowHistory(first)
    for i,group in opts.groupby("row",sort=False):
        ratios,values,details,picks=close_one(first,h,i,group,explain=True)
        for key in NEAR:
            if ratios[picks[key]]!=round(100*main.at[i,key+"_ratio"]):
                raise ValueError("逐颗解释与原回放选择不一致")
        for d in details:
            j = d["j"]
            yield dict(case_no=i+1,alt=ratios[j]/100,proposed=values[j],chosen=picks["close20"]==j,
                       decay_chosen=picks["decay"]==j,**d)


def readable(first):
    output = first.copy()
    df = np.rint(output.df*100).astype(int)
    ratio = np.rint(output.close20_ratio*100).astype(int)
    output["estimate"] = command(df,ratio)
    output["conclusion"] = np.select([output.estimate>output.value,output.estimate<output.value,output.live_options==0],
                                    ["拟升档","拟降档","保留，无相似档"], default="保留，未满足条件")
    output["clean"] = np.where(output.clean,"是","否")
    output["actual"] = output.outcome.map(CONCLUSIONS)
    output.loc[output.estimate==output.value,"close20_n"] = np.nan
    fields = [k for k in TITLES if k in output]
    return output[fields].rename(columns=TITLES)


def main():
    arg = argparse.ArgumentParser(description=__doc__)
    arg.add_argument("--out",default="cycles")
    arg.add_argument("--first-source",required=True)
    args = arg.parse_args()
    folder = run_folder(args.out)
    first = all_first(folder)
    if "close20_ratio" not in first:
        raise ValueError("请先运行 cycle_refine.py")
    main = first[first.part=="test"].copy()
    main.index = main.case_no-1
    a = measured(run_folder(args.first_source))
    if not np.array_equal(main.value,a.value.loc[main.index]) or not np.array_equal(main.y,a.y.loc[main.index]):
        raise ValueError("指令与原回放不同")
    options = pd.DataFrame(explain_options(a,main))
    write_table(options,folder/"close_candidates.csv")
    readable(main).to_csv(folder/"逐颗首推试算.csv", index=False, encoding="utf-8-sig",float_format="%.2f")
    print("checked",len(main),"products and",len(options),"alternatives")


if __name__=="__main__":
    main()
