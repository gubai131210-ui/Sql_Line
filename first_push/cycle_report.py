"""五推上限实验的本地汇总。清楚区分有实绩的轨迹、配对排序和模拟。"""
import argparse
import json
from pathlib import Path

import numpy as np
import pandas as pd

from cycle_evidence import all_first, evidence
from dose_report import compact, read_table, records
from source import POINTS
from evaluate import output_dir

TEMPLATE = Path(__file__).with_name("cycle_dashboard.html")
BANDS = [1,3,5]
METHODS = ["larger","flip_down","lookup","median","last20","self_gain","six_median","six_recent",
           "intervals","logit","cart","knn","gb_static","gb_feedback","cat","two_step","combined"]


def day_limits(daily, columns, seed=360):
    """重采样单位是生产日。各颗重复模拟先取均值，不把重复抽样当作新增产品。"""
    rng = np.random.default_rng(seed)
    n = len(daily)
    if n < 2:
        return np.full((2,len(columns)),np.nan)
    ix = rng.integers(n, size=(2500, n))
    count = daily.products.to_numpy()[ix].sum(axis=1)
    total = daily[columns].to_numpy()[ix].sum(axis=1)
    return np.quantile(total/count[:, None], [.025,.975], axis=0)


def ranking_intervals(pairs):
    scored = pairs[(pairs.part=="test") & (pairs.y0!=pairs.y1)]
    sets = dict(all=scored.step>=1, near=scored.near, available=scored.supported, shape=scored.rms<=4)
    stages = {"first": scored.step==1, "later": scored.step>1, "2": scored.step==2, "3-4": scored.step>2}
    for subset, flag in sets.items():
        for stage, selected in stages.items():
            g = scored[flag & selected]
            if g.empty:
                continue
            dif = g[METHODS].sub(g.larger, axis=0).mul((g.y1-g.y0)/2, axis=0)
            daily = dif.assign(products=1).groupby(g.day).sum()
            low, high = day_limits(daily,METHODS)
            for k, method in enumerate(METHODS):
                yield dict(subset=subset, group=stage, method=method, n=len(g), days=len(daily),
                           delta=dif[method].mean(), low=low[k], high=high[k])


def check_simulation(sim):
    if sim.duplicated(["engine","method","month"]).any():
        raise ValueError("模拟组重复")
    by_step = sim[[f"pass{k}" for k in range(1,6)]].to_numpy()
    if (by_step<0).any() or (sim.failed<0).any() or (sim.products<=0).any() or (sim.repeats<=0).any():
        raise ValueError("样本计数无效")
    rates = sim[[f"rate{k}" for k in range(1,6)]].to_numpy()
    if not np.allclose(np.cumsum(by_step,axis=1)/sim.n.to_numpy()[:,None],rates,atol=1e-7):
        raise ValueError("逐推次累计合格率与计数不一致")
    attempts = by_step@np.arange(1,6)+sim.failed.to_numpy()*5
    if not np.array_equal(sim.attempts, attempts) or (sim.attempts > sim.n*5).any():
        raise ValueError("推动次数或停止条件不一致")
    if not (by_step.sum(axis=1)+sim.failed==sim.n).all() or not (sim.products*sim.repeats==sim.n).all():
        raise ValueError("模拟分母不一致")
    if not (sim.loc[sim.method=="original",[f"delta{i}" for i in range(1,6)]]==0).all().all():
        raise ValueError("自身对照出现非零变化")
    if not np.allclose((sim.rescue5-sim.loss5)/sim.n, sim.delta5, atol=1e-7):
        raise ValueError("净变化与五推转归不一致")
    if not np.allclose((sim.first_new-sim.first_lost)/sim.n, sim.delta1, atol=1e-7):
        raise ValueError("净变化与首推转归不一致")


def band_rows(daily):
    daily = daily.assign(month=daily.day.str[:7])
    for (month,method,engine,lower), g in daily.groupby(["month","method","engine","lower"]):
        n = g.products.sum()
        row = dict(month=month, method=method, engine=engine, lower=lower, products=n)
        for k in BANDS:
            row[f"diff{k}"] = g[f"d{k}"].sum()/n
            row[f"gained{k}"] = g[f"gained{k}"].sum()
            row[f"lost{k}"] = g[f"lost{k}"].sum()
            if not np.isclose(row[f"diff{k}"], (row[f"gained{k}"]-row[f"lost{k}"])/n):
                raise ValueError("分段转归与净变化不一致")
        yield row


def scenario_rows(sim, daily):
    check_simulation(sim)
    for (engine,method), g in sim.groupby(["engine","method"]):
        by_day = daily[(daily.engine==engine)&(daily.method==method)].groupby("day").sum(numeric_only=True)
        products = int(g.products.sum())
        if products != by_day.products.sum():
            raise ValueError("重复模拟计为新增样本")
        total = g.n.sum()
        row = dict(engine=engine,method=method,products=products, runs=int(total),
                   avg=g.attempts.sum()/total, reference_avg=g.base_attempts.sum()/total,
                   reverse=g.reverse.sum()/total, reference_reverse=g.base_reverse.sum()/total,
                   changed_fraction=g.affected.sum()/total, far_fraction=g.far.sum()/max(g.borrowed.sum(),1))
        row["new_first"] = (g.first_new/g.repeats).sum()
        row["lost_first"] = (g.first_lost/g.repeats).sum()
        lo,hi = day_limits(by_day,[f"d{k}" for k in BANDS])
        for idx,k in enumerate(BANDS):
            actual = np.average(g[f"rate{k}"], weights=g.n)
            reference = np.average(g[f"base{k}"], weights=g.n)
            diff = by_day[f"d{k}"].sum()/products
            if not np.isclose(diff,actual-reference,atol=1e-7):
                raise ValueError("按日配对与分月汇总不一致")
            row.update({f"rate{k}": actual, f"ref{k}": reference, f"diff{k}": diff,
                        f"lo{k}": lo[idx], f"hi{k}": hi[idx]})
        yield row


def review_cases(folder, observed):
    trace = read_table(folder,"trace")
    trace = trace[trace.part=="test"].sort_values(["case_no","step"])
    shadow = read_table(folder,"shadow")
    fields = ["case_no","step","alternatives","one_step_ratio","six_median_ratio","cross_ratio",
              "dual_ratio","knn_ratio","cat_ratio","restrained_ratio","live20_ratio","live50_ratio",
              "hour_ratio","cautious20_ratio","live20_vote_ratio","together_ratio"]
    fields += [k for k in ("benefit_ladder_ratio","recent_ladder_ratio") if k in shadow]
    trace = trace.merge(shadow[fields], how="left", on=["case_no","step"], validate="one_to_one")
    if (folder/"extra_shadow.csv").exists():
        later = read_table(folder,"extra_shadow")
        extra = all_first(folder).set_index("case_no")
        cols = ["steady_ratio","flip_only_ratio","guard_knn_ratio"]
        trace = trace.merge(later[["case_no","step",*cols]],how="left",on=["case_no","step"],validate="one_to_one")
        fields.extend(cols)
        # 首推动作在看到复测间隔之前就已确定，延迟的首推也应能通过建议筛选找到。
        first = trace.step==1
        mapping = {"close20":"close20", "decay":"decay", "live20":"live20",
                   "benefit_ladder":"benefit", "recent_ladder":"recent"}
        for key,source in mapping.items():
            name, field = key+"_ratio", source+"_ratio"
            if field not in extra:
                continue
            trace.loc[first,name] = trace.loc[first,"case_no"].map(extra[field])
            if name not in fields:
                fields.append(name)
    if (trace.step>5).any() or not trace.clean.eq(trace.alternatives.notna()).all():
        raise ValueError("观测轨迹与可评分样本不一致")
    if trace.case_no.nunique() != observed["n"]:
        raise ValueError("主回放分母不一致")
    cols = ["case_no","time","step","pos","df","ratio","value","direction","post","residual",
            "outcome","gap","clean","known","delayed","point_ok",*fields[2:]]
    return compact(trace,cols)


def explanation(folder,source):
    if source is None or not (folder/"close_candidates.csv").exists():
        return {}
    details = read_table(folder,"close_candidates")
    first = all_first(folder)
    first = first[first.part=="test"]
    if len(details)!=first.live_options.sum():
        raise ValueError("单颗比较表没有覆盖全部候选比例")
    points = read_table(source,"decisions").set_index("case_no",verify_integrity=True)
    inputs = points.loc[first.case_no,POINTS].reset_index()
    fields = ["case_no","alt","proposed","chosen","close20_n","reason","base_peak","alt_peak",
              "base_share","alt_share","alt_reverse"]
    return dict(points=compact(inputs,["case_no",*POINTS]),
                details=compact(details.reindex(columns=fields),fields))


def compose(folder, source=None):
    info = json.loads((folder/"cycle_snapshot.json").read_text(encoding="utf-8"))
    data = {k: records(read_table(folder,k)) for k in ["observed","responses","ranking","forecast","policy"]}
    data["info"] = info
    obs = next(r for r in data["observed"] if r["region"]=="focus" and r["month"]=="all")
    data["trace"] = review_cases(folder,obs)
    data.update(evidence(folder,source))
    data.update(explanation(folder,source))
    for key in ["window_forecast","stress","first_ablation","later_stress","later_matches"]:
        data[key] = records(read_table(folder,key)) if (folder/f"{key}.csv").exists() else []
    intervals = pd.DataFrame(ranking_intervals(read_table(folder,"pairs")))
    intervals.to_csv(folder/"rank_uncertainty.csv", index=False, float_format="%.8f")
    data["intervals"] = records(intervals)
    sim = read_table(folder,"simulation")
    if sim.empty:
        raise ValueError("请先运行带 --repeats 正整数的五推回放")
    daily = read_table(folder,"daily")
    if (folder/"extra_simulation.csv").exists():
        extra = read_table(folder,"extra_simulation")
        sim = pd.concat([sim,extra],ignore_index=True)
        daily = pd.concat([daily,read_table(folder,"extra_daily")],ignore_index=True)
    summary = pd.DataFrame(scenario_rows(sim,daily))
    bands = pd.DataFrame(band_rows(daily))
    bands.to_csv(folder/"bands.csv", index=False, float_format="%.8f")
    data["bands"] = records(bands)
    summary.to_csv(folder/"scenarios.csv", index=False, float_format="%.8f")
    data["summary"],data["sim"] = records(summary),records(sim)
    return data


def render(data):
    payload = json.dumps(data, ensure_ascii=False, separators=(",",":"), allow_nan=False)
    safe = payload.replace("<",r"\u003c").replace(">",r"\u003e").replace("&",r"\u0026")
    template = TEMPLATE.read_text(encoding="utf-8")
    if template.count("__CYCLE_JSON__") != 1:
        raise ValueError("模板数据占位符数目错误")
    return template.replace("__CYCLE_JSON__",safe)


def main():
    arg = argparse.ArgumentParser(description=__doc__)
    arg.add_argument("--out",default="cycles")
    arg.add_argument("--first-source", help="同一快照的首推研究目录，启用分档边界和近时实绩比较")
    args = arg.parse_args()
    folder = output_dir(args.out)
    source = output_dir(args.first_source) if args.first_source else None
    result = folder/"report.html"
    result.write_text(render(compose(folder,source)),encoding="utf-8")
    print(result)


if __name__ == "__main__":
    main()
