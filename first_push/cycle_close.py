"""仅在原档和候选都靠近供体指令时比较，避免拿小指令的响应做远距离外推。"""
import numpy as np

from cycle_window import HOUR, WindowHistory, score_window, window_options
from samples import LIMIT

NEAR = ["close20", "decay"]


def close_pool(ref, alt, y):
    ok = np.abs(y-ref)*100 <= 15*y
    return ok & (np.abs(y-alt)*100 <= 15*y)


def fraction_far(values, v):
    if len(values)==0:
        return np.nan
    return np.mean(np.abs(values-v)*100 > 15*values)


def decay_score(z, gains, age, values):
    """最近 100 颗，每 12 小时权重减半。若损失历史合格的机会按双倍计。"""
    if len(age)==0:
        return 0., 0.
    mass = np.exp(-np.log(2)*age/12)
    w = mass/mass.sum()
    effective = 1./(w @ w)
    if effective < 10-1e-8:
        return 0., effective
    residual = z - gains*values[:, None, None]
    peak = np.abs(residual).max(axis=2)
    ok = peak <= LIMIT+1.e-8
    reverse = (residual[1,:,0] < -LIMIT-1.e-8) @ w
    if reverse > .05+1e-8 or np.diff(np.maximum(0.,peak-LIMIT) @ w)[0] >= -1e-8:
        return 0., effective
    gained = (ok[1] & ~ok[0]) @ w
    lost = (ok[0] & ~ok[1]) @ w
    score = gained-2*lost
    return (score if score >= .02-1e-8 else 0.), effective


def projection_detail(small):
    if small["peak"] is None:
        return dict(reason="few_neighbors")
    old, new = small["peak"]
    p0, p1 = small["pass_fraction"]
    reverse = small["reverse"][1]
    reason = "eligible"
    if max(14.,old)-max(14.,new) < .5-1e-8:
        reason = "low_gain"
    elif reverse > .05:
        reason = "reverse_risk"
    elif p1 < p0-1e-8:
        reason = "less_often"
    if (reason=="eligible") != (small["index"]==1):
        raise ValueError("近指令说明和原筛选不一致")
    return dict(reason=reason, base_peak=float(old/100), alt_peak=float(new/100),
                base_share=float(p0), alt_share=float(p1), alt_reverse=float(reverse))


def support_scores(index, commands, row, values, explain=False):
    pool = index.completed(row)
    result = []
    for j, alt in enumerate(values[1:],start=1):
        ids = pool[close_pool(values[0], alt, commands[pool])][-100:]
        pair = values[[0,j]]
        gains, z = index.gain[ids], index.z[row]
        small = score_window(z,gains[-20:],pair,10)
        score = 0.
        if small["index"]==1:
            score = float(-np.diff(np.maximum(small["peak"],14.))[0])
        age = (index.start[row]-index.end[ids])/HOUR
        decay, effective = decay_score(z,gains,age,pair)
        result.append(dict(j=j,delta=abs(int(alt-values[0])),close20=score,decay=decay,
                           n=len(ids),effective=effective))
        if explain:
            result[-1].update(projection_detail(small),close20_n=min(len(ids),20))
    return result


def select_index(ranked, name):
    best = max(ranked,key=lambda opt:(opt[name], -opt["delta"]))
    return best["j"] if best[name]>0 else 0


def close_one(first, history, i, group, *, explain=False):
    commands = first.value.to_numpy(int)
    values = np.r_[commands[i],group.proposed.to_numpy(int)]
    ratios = np.r_[int(first.ratio.iat[i]),group.alt.to_numpy(int)]
    ratings = support_scores(history,commands,i,values,explain)
    pick = {k: select_index(ratings,k) for k in NEAR}
    return ratios,values,ratings,pick


def close_actions(first, active, old):
    """按单颗窗口算法的同一档位来源复算，另计原 20 颗方案的大跨度外推占比。"""
    opts = window_options(first,active)
    out = first.loc[active,["ratio"]].rename(columns={"ratio":"original"})
    for k in NEAR:
        out[k+"_ratio"] = out.original.astype(int)
    out["close20_n"], out["decay_effective"] = 0,0.
    out["live20_far"] = np.nan
    history = WindowHistory(first)
    commands = first.value.to_numpy(int)
    items = []
    for i, group in opts.groupby("row",sort=False):
        ratios,values,ratings,pick = close_one(first,history,i,group)
        a,b = pick["close20"],pick["decay"]
        n = min(20,ratings[a-1]["n"]) if a else 0
        effective = ratings[b-1]["effective"] if b else 0.
        far = np.nan
        if commands[i]!=old[i]:
            ids = history.completed(i)[-20:]
            far = fraction_far(commands[ids],old[i])
        items.append((i, ratios[a],ratios[b],n,effective,far))
    for j,k in enumerate(["close20_ratio","decay_ratio","close20_n","decay_effective","live20_far"],1):
        out.loc[[x[0] for x in items],k] = [x[j] for x in items]
    return out.drop(columns="original")
