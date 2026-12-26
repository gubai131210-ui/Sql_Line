"""复核一档规则的升档边界、近指令窗口和有方向限制的近邻策略。"""
import argparse
import json

import numpy as np
import pandas as pd
from threadpoolctl import threadpool_limits

from cycle_close import close_actions
from cycle_models import REFINED, decide
from cycle_replay import cutoff, history_before
from cycle_rules import Bank, current
from cycle_samples import main_rows, make_cycles
from cycle_sim import ENGINES, Trial, paired_result, supported_factories
from cycle_single import NeighborOnly
from cycle_window import FIRST_FIELDS
from dose_replay import run_folder, write_table
from dose_report import read_table
from evaluate import FOLDS
from samples import command
from source import load_records


def with_first(steps, source):
    first = steps[steps.step==1]
    known = source.set_index("case_no",verify_integrity=True)
    active = first.case_no.isin(known.index)
    original = first.loc[active]
    previous = known.loc[original.case_no]
    if not np.array_equal(original.value, previous.value) or not np.array_equal(original.y, previous.y):
        raise ValueError("原档或结果与主回放不一致")
    result = steps.copy()
    for key in ["live20", "live50", "cautious20", "recent", "benefit"]:
        field = key+"_ratio"
        if field in previous:
            ratio = np.rint(previous[field].to_numpy()*100).astype(int)
            result.loc[original.index,field] = ratio
    x = first[FIRST_FIELDS].reset_index(drop=True)
    x["value"] = x.value.astype(int)
    old = x.value.to_numpy().copy()
    old[active.to_numpy()] = command(original.df.to_numpy(int), result.live20_ratio.loc[original.index].to_numpy(int))
    extra = close_actions(x, active.to_numpy(), old)
    extra.index = original.index
    result.loc[extra.index,extra.columns] = extra.to_numpy()
    extra["case_no"] = original.case_no
    extra[["close20_ratio","decay_ratio"]] /= 100
    return result, extra


def decisions(raw, bank, nearest):
    data = raw[raw.clean].reset_index(drop=True)
    later = ["one_step","steady","flip_only","guard_knn","knn"]
    opts, picks, _ = decide(bank,nearest,current(data),data.ratio.to_numpy(int),later)
    out = data[["case_no","month","step","direction","value","drop","df","y","ratio"]].copy()
    out[["drop","df","ratio"]] /= 100
    for name in later:
        idx = picks[name]
        out[name] = opts.value[idx]
        out[name+"_ratio"] = opts.ratio[idx]/100
    return out


def check_original(row, original):
    ref = original[(original.engine==row["engine"]) & (original.method=="original")]
    keys = ["n","attempts","reverse","borrowed","far","failed",*[f"pass{i}" for i in range(1,6)]]
    if len(ref)!=1 or any(row[k]!=ref[k].iloc[0] for k in keys):
        raise ValueError("复核的原策略和主回放不一致")


def run_month(raw, bank, nearest, original, daily, ms):
    raw = supported_factories(raw,bank)
    if raw.empty:
        return
    trial = Trial(raw,bank,nearest,ms)
    for engine in ENGINES:
        orig, base = trial.run("original",engine)
        check_original(paired_result(trial,"original",engine,orig,base,orig,base,None),original)
        for key,(field,_) in REFINED.items():
            if field and field not in raw:
                continue
            hit, stats = trial.run(key,engine)
            yield paired_result(trial,key,engine,hit,stats,orig,base,daily)


def run_checks(folder, steps):
    orig = read_table(folder,"simulation")
    if orig.empty or orig.repeats.nunique()!=1:
        raise ValueError("需要统一重复次数的主回放")
    repeats = int(orig.repeats.iloc[0])
    main = steps[main_rows(steps)]
    daily, rows, alternatives = [], [], []
    for month in FOLDS:
        raw = main[main.month==month]
        if raw.empty:
            continue
        bank = Bank(history_before(steps,cutoff(month,"test")))
        model = NeighborOnly(bank)
        alternatives.append(decisions(raw, bank, model))
        observed = orig[orig.month==month]
        for row in run_month(raw,bank,model,observed,daily,repeats):
            rows.append(dict(month=month,**row))
        print("checked",month,"products",int((raw.step==1).sum()),flush=True)
    write_table(pd.concat(alternatives,ignore_index=True),folder/"extra_shadow.csv")
    write_table(pd.DataFrame(rows),folder/"extra_simulation.csv")
    write_table(pd.DataFrame(daily),folder/"extra_daily.csv")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out",default="cycles")
    folder = run_folder(parser.parse_args().out)
    info = json.loads((folder/"cycle_snapshot.json").read_text(encoding="utf-8"))
    high, records = load_records(info["max_id"],full_trace=True)
    steps, _ = make_cycles(records)
    del records
    print("checking snapshot", high, flush=True)
    with threadpool_limits(limits=1):
        steps, extra = with_first(steps,read_table(folder,"first_actions"))
        write_table(extra,folder/"extra_first.csv")
        print("close comparison",len(extra),flush=True)
        run_checks(folder,steps)


if __name__=="__main__":
    main()
