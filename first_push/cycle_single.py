"""单颗产品最多 5 推。每次复测后用追加后的本地 JSON 重算，不下发、不改库。"""
import argparse
import json
from pathlib import Path

import numpy as np
import pandas as pd
from threadpoolctl import threadpool_limits

from cycle_close import NEAR, close_one
from cycle_models import COMBINATIONS, REFINED, Nearest, decide
from cycle_replay import cutoff, history_before
from cycle_rules import Bank, cell
from cycle_samples import MAX_PUSH, Z, aligned, make_cycles
from cycle_window import FIRST_FIELDS, LIVE, WINDOWS, WindowHistory, measure_options, window_options
from dose_single import hundredth, propose, read_measurement
from samples import LIMIT, MOVES, build_samples, geometry
from source import POINTS, load_records

DEFAULT = "close20_guard"
SINGLE_POLICIES = ["original", "one_step", "retest", *COMBINATIONS, *REFINED]


def parse_request(payload):
    if not isinstance(payload, dict) or set(payload) != {"factory", "measurements"}:
        raise ValueError("需要厂别和按顺序追加的 measurements 数组")
    data = payload["measurements"]
    if not isinstance(data, list) or not 1 <= len(data) <= MAX_PUSH+1:
        raise ValueError("只接受初测及至多 5 次复测")
    result = []
    for i, item in enumerate(data):
        if not isinstance(item, dict) or not {"time", "points"} <= set(item):
            raise ValueError("每条记录需要完整本地时间和十二点")
        p = item["points"]
        if not isinstance(p, list) or len(p) != 12:
            raise ValueError("需要按顺序提供 12 点")
        values = np.array([[hundredth(k) for k in p]])
        passed = geometry(values)[0] <= LIMIT
        if passed and i+1 != len(data):
            raise ValueError("产品此前已达标，不能继续推")
        rec = dict(item)
        # 终止测量不需要下一动作。临时字段只用于复用量测格式校验。
        if passed or i == MAX_PUSH:
            diff = values[0, :6]-values[0, 6:]
            j = int(np.abs(diff).argmax())
            rec.update(pos=j+1+(6 if diff[j] > 0 else 0), ratio=1)
        if "factory" in rec:
            raise ValueError("厂别仅在顶层提供一次")
        row = read_measurement(dict(factory=payload["factory"], **rec))
        if result and row["time"] <= result[-1]["time"]:
            raise ValueError("时间须严格递增")
        result.append(row)
    return result


def terminal(rows):
    last = rows[-1]
    passed = last["df"] <= LIMIT
    if not passed and len(rows) <= MAX_PUSH:
        return None
    return dict(offline_only=True, completed_pushes=len(rows)-1, passed=bool(passed),
                reason="passed" if passed else "failed_after_five", stop=True,
                next_step=None, chosen_ratio=None, chosen_value=0, df=last["df"]/100)


def point_values(r):
    return np.array([[r[k] for k in POINTS]])


def build_state(rows):
    now, prev = rows[-1], rows[-2]
    pos = now["pos"]
    before = aligned(point_values(prev), np.array([prev["pos"]]))[0]
    after = aligned(point_values(now), np.array([prev["pos"]]))[0]
    z = aligned(point_values(now), np.array([pos]))[0]
    delta = (pos-prev["pos"]) % 12
    direction = {0: "same", 6: "opposite"}.get(delta, "other")
    state = dict(factory=now["factory"], step=len(rows), pos=pos, df=now["df"],
                 initial=rows[0]["df"], average=point_values(now).mean(), direction=direction,
                 prev_pos=prev["pos"], prev_df=prev["df"], prev_ratio=prev["ratio"],
                 prev_value=prev["value"], prev_residual=after[0], prev_gain=(before[0]-after[0])/prev["value"],
                 drop=prev["df"]-now["df"], prev_movement=np.linalg.norm(after-before), **dict(zip(Z, z)))
    return pd.DataFrame([state])


class NeighborOnly:
    """单颗离线复算仅拟合近邻索引，避免重复训练其它无关模型。"""
    def __init__(self, bank):
        train = bank.training
        self.model = Nearest(train, train.value.to_numpy(), train.y.to_numpy(int))

    def score(self, s, row, v, names):
        if set(names)-{"knn", "intervals", "six_median"}:
            raise ValueError("单颗入口未加载所需模型")
        return {"knn": self.model.predict(s, row, v)}


def retest(rows, bank, method="one_step"):
    s = build_state(rows)
    keys = cell(s)
    methods = ["original", "one_step", "steady", "flip_only", "six_median", "retest", "intervals"]
    models = None
    if method in {"agree_again", "knn", "guard_knn"}:
        methods += ["knn", "agree_again", "guard_knn"]
        models = NeighborOnly(bank)
    opts, pick, scores = decide(bank, models, s, np.array([rows[-1]["ratio"]]), methods)
    chosen = int(pick[method][0])
    residual = s[Z].to_numpy()[0] - bank.median[keys[0]]*opts.value[:, None]
    options = [dict(ratio=r/100, value=int(v), projected_abs=(np.abs(z)/100).round(4).tolist(),
                    projected_peak=float(np.max(abs(z))/100), historical_score=float(p))
               for r, v, z, p in zip(opts.ratio, opts.value, residual, scores["intervals"])]
    if "knn" in scores:
        for item, score in zip(options, scores["knn"]):
            item["knn_score"] = float(score)
            item["knn_gain"] = float(score-scores["knn"][0])
    ratios = {name: float(opts.ratio[ix[0]]/100) for name, ix in pick.items()}
    return dict(chosen_ratio=ratios[method], chosen_value=int(opts.value[chosen]),
                reason=method if chosen else ("keep" if opts.supported[0] else "no_support"),
                direction=s.direction.iloc[0], prev_gain=float(s.prev_gain.iloc[0]),
                forced_down=bool(chosen and s.direction.iloc[0]=="opposite" and
                                 method in {"steady","one_step","flip_only","agree_again","guard_knn"}),
                ratios=ratios, comparisons=options, late_proxy=len(rows)==MAX_PUSH)


def window_first(now, steps, method):
    if not 26 <= now["df"] <= 50:
        return dict(reason="outside_focus")
    p = point_values(now)
    z = aligned(p, np.array([now["pos"]]))[0]
    pending = dict(now, end=now["time"], clean=False, average=p.mean(),
                   **dict(zip(Z, z)), **{k: np.nan for k in MOVES})
    earlier = steps.loc[(steps.step==1) & (steps.end < now["time"]), FIRST_FIELDS]
    frame = pd.concat([earlier, pd.DataFrame([pending], columns=FIRST_FIELDS)], ignore_index=True)
    i = len(frame)-1
    opts = window_options(frame, frame.index==i)
    if opts.empty:
        return dict(reason="no_comparable_actions")
    if method in NEAR:
        return close_request(frame, i, opts, method)
    ratios, values, scores, picks = measure_options(frame, WindowHistory(frame), i, opts)
    k = picks[method]
    name = method if method in WINDOWS else "live20"
    return dict(chosen_ratio=float(ratios[k]/100), chosen_value=int(values[k]),
                reason=method if k else "keep", neighbors={n: x["n"] for n, x in scores.items()},
                ratios={n: float(ratios[idx]/100) for n, idx in picks.items()},
                comparisons=display_options(ratios, values, scores[name]), evidence_window=name)


def close_request(frame, i, opts, method):
    ratios, values, comparison, picked = close_one(frame, WindowHistory(frame), i, opts, explain=True)
    k = picked[method]
    details = [dict(ratio=float(ratios[item["j"]]/100),value=int(values[item["j"]]),**item)
               for item in comparison]
    return dict(chosen_ratio=float(ratios[k]/100), chosen_value=int(values[k]),
                reason=method if k else "keep", comparisons=details,
                ratios={n: float(ratios[idx]/100) for n, idx in picked.items()})


def display_options(ratios, values, score):
    items = []
    for i, (r, v) in enumerate(zip(ratios, values)):
        row = dict(ratio=float(r/100), value=int(v))
        if score["peak"] is not None:
            row.update(projected_peak=float(score["peak"][i]/100),
                       historical_score=float(score["pass_fraction"][i]),
                       reverse_fraction=float(score["reverse"][i]))
        items.append(row)
    return items


def dose_first(now, records, field):
    first, _ = build_samples(records)
    result = propose(first, now)
    if not 26 <= now["df"] <= 50:
        return dict(reason="outside_focus")
    key = field.split("_")[0]
    if key == "priority":
        shared = result["chosen_value"] == result.get("recent_value") == result.get("benefit_value")
        key = "chosen" if shared else "original"
    if key == "strict":
        key = "chosen"
    if key+"_ratio" not in result:
        key = "original"
    result["chosen_ratio"] = result[key+"_ratio"]
    result["chosen_value"] = result[key+"_value"]
    result["reason"] = field if result["chosen_value"] != now["value"] else "keep"
    return result


def analyze(rows, records, policy=DEFAULT):
    stop = terminal(rows)
    if stop:
        return stop
    now = rows[-1]
    if policy not in SINGLE_POLICIES:
        raise ValueError("未知的离线组合")
    result = dict(offline_only=True, stop=False, completed_pushes=len(rows)-1, next_step=len(rows), policy=policy,
                  original_ratio=now["ratio"]/100, original_value=now["value"], df=now["df"]/100,
                  chosen_ratio=now["ratio"]/100, chosen_value=now["value"], reason="no_history")
    if any(not 10 <= (b["time"]-a["time"]).total_seconds() <= 30 for a, b in zip(rows, rows[1:])):
        return dict(result, reason="outside_continuous_history")
    field, later = COMBINATIONS.get(policy) or REFINED.get(policy, (None, policy))
    if policy == "original" or not 26 <= rows[0]["df"] <= 50:
        return dict(result, reason="original" if policy=="original" else "outside_focus")
    if len(rows)==1 and field is None:
        return dict(result, reason="original_first")
    if len(rows)==1 and field.removesuffix("_ratio") not in LIVE+NEAR:
        return dict(result, **dose_first(now, records, field))
    steps, _ = make_cycles(records)
    if len(rows)==1:
        return dict(result, **window_first(now, steps, field.removesuffix("_ratio")))
    start = rows[0]["time"]
    slot = "check" if start.day <= 7 else ("valid" if start.day <= 14 else "test")
    freeze = cutoff(start.strftime("%Y-%m"), slot)
    hist = history_before(steps, freeze)
    if hist.empty:
        return result
    result.update(retest(rows, Bank(hist), later))
    result["frozen_at"] = str(freeze)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--request", required=True, type=Path, help="本颗按时间排列的初测和复测")
    parser.add_argument("--max-id", type=int)
    parser.add_argument("--policy", choices=SINGLE_POLICIES, default=DEFAULT)
    args = parser.parse_args()
    rows = parse_request(json.loads(args.request.read_text(encoding="utf-8-sig")))
    result = terminal(rows)
    if result is None:
        high, records = load_records(args.max_id, full_trace=True)
        with threadpool_limits(limits=1):
            result = dict(max_id=high, **analyze(rows, records, args.policy))
    print(json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
