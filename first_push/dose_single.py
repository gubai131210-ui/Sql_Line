"""给定单颗初测，按历史回放的同一规则计算比例。输入输出均为本地文件或终端。"""
import argparse
import json
import re
from decimal import Decimal, InvalidOperation
from pathlib import Path

import numpy as np
import pandas as pd
from threadpoolctl import threadpool_limits

from dose_features import state_features, supported_set
from dose_guard import EVIDENCE, add_scores, cautious, rank_options
from dose_models import compare_models
from dose_recent import RECENT_COLUMNS, RecentTransfer, benefit_filter, recent_filter, recent_policy
from dose_replay import first_week
from dose_support import SupportIndex
from evaluate import windows
from features import features
from samples import LIMIT, MOVES, build_samples, command, geometry
from source import POINTS, load_records


def hundredth(value):
    try:
        scaled = 100 * Decimal(str(value))
    except InvalidOperation as exc:
        raise ValueError("请输入十进制数") from exc
    if not scaled.is_finite() or scaled < 0 or scaled > 10**7 or scaled != int(scaled):
        raise ValueError("量测值及比例必须非负，精度不超过两位小数")
    return int(scaled)


def read_measurement(request):
    if not isinstance(request, dict) or set(request) != {"time", "factory", "pos", "points", "ratio"}:
        raise ValueError("仅接受 time、factory、pos、points、ratio 五个字段")
    if not isinstance(request["points"], list) or len(request["points"]) != 12:
        raise ValueError("需要按 1～12 顺序输入十二个点值")
    factory, pos = str(request["factory"]), request["pos"]
    if factory not in {"38", "46"} or type(pos) is not int or not 1 <= pos <= 12:
        raise ValueError("厂别或 PLC 点号无效")
    fmt = r"[0-9]{4}-[0-9]{2}-[0-9]{2}[ T][0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,9})?"
    if not isinstance(request["time"], str) or re.fullmatch(fmt, request["time"]) is None:
        raise ValueError("请按 YYYY-MM-DD HH:MM:SS 输入完整的本地时间，可附小数秒")
    t = pd.Timestamp(request["time"])
    if pd.isna(t) or t.tz is not None:
        raise ValueError("请提供与采集机相同的本地时间，不含时区")
    p = [hundredth(v) for v in request["points"]]
    ratio = hundredth(request["ratio"])
    df = int(geometry(np.array([p]))[0])
    value = command(df, ratio)
    if df > LIMIT and p[(pos+5) % 12]-p[pos-1] != df:
        raise ValueError("PLC 点号与最大对径差的较小端不符")
    if df > LIMIT and value <= 0:
        raise ValueError("当前比例对应无效修正值")
    return dict(time=t, factory=factory, pos=pos, ratio=ratio, value=value,
                df=df, **dict(zip(POINTS, p)))


def request_from_case(a, number):
    if not 1 <= number <= len(a):
        raise ValueError("匿名编号超出当前快照范围")
    row = a.iloc[number-1]
    return read_measurement(dict(time=str(row.time), factory=row.factory, pos=int(row.pos),
                                 points=[row[k]/100 for k in POINTS], ratio=row.ratio/100))


def prepare(a, row):
    # 只取已完成的历史首推。末行占位不会进入任何训练、校准、历史反馈或支持统计。
    past = a[a.end < row["time"]]
    pending = dict(row, end=row["time"]+pd.Timedelta(seconds=1),
                   y=np.nan, residual=np.nan, **{k: np.nan for k in MOVES})
    history = pd.concat([past, pd.DataFrame([pending])], ignore_index=True)
    month = row["time"].strftime("%Y-%m")
    split = (first_week if row["time"].day <= 7 else windows)(history, month)
    return history, split


def propose(a, row):
    result = dict(factory=row["factory"], pos=row["pos"], df=row["df"]/100,
                  original_ratio=row["ratio"]/100, original_value=row["value"],
                  chosen_ratio=row["ratio"]/100, chosen_value=row["value"],
                  offline_only=True, reason="insufficient_history", comparisons=[])
    if row["df"] <= LIMIT:
        return dict(result, chosen_ratio=None, chosen_value=0, reason="already_passed")
    if row["df"] > 60:
        return dict(result, reason="above_060")
    history, split = prepare(a, row)
    mask = history.index == history.index[-1]
    opts = supported_set(history, mask)
    if opts.empty:
        return result
    for fold in ("train", "cal"):
        subset = history.loc[split[fold] & history.df.between(26, 50)]
        if len(subset) < 80 or subset.y.nunique() < 2:
            return dict(result, reason="insufficient_training")
    return score_one(history, split, opts, result)


def score_one(history, split, opts, result):
    x, _ = features(history)
    state = state_features(history, x)
    SupportIndex(history, state).attach(opts)
    RecentTransfer(history, state).attach(opts)
    for name, model in compare_models(history, x, state, split, decisions_only=True):
        add_scores(name, model, state, opts)
    explore = cautious(history.tail(1), opts).iloc[0]
    recent = recent_policy(history.tail(1), opts).iloc[0]
    benefit = recent_policy(history.tail(1), opts, benefit=True).iloc[0]
    item = cautious(history.tail(1), opts, context=True).iloc[0]
    out = rank_options(opts, context=True)
    out["recent_ok"] = recent_filter(out)
    out["benefit_ok"] = benefit_filter(out)
    out["alt"] = out.alt/100
    fields = EVIDENCE + RECENT_COLUMNS + ["recent_ok", "benefit_ok"]
    return dict(result, chosen_ratio=float(item.chosen_ratio/100),
                chosen_value=int(item.chosen_value), reason=item.reason,
                explore_ratio=float(explore.chosen_ratio/100), explore_value=int(explore.chosen_value),
                recent_ratio=float(recent.chosen_ratio/100), recent_value=int(recent.chosen_value),
                benefit_ratio=float(benefit.chosen_ratio/100), benefit_value=int(benefit.chosen_value),
                comparisons=json.loads(out[fields].to_json(orient="records", double_precision=8)))


def main():
    arg = argparse.ArgumentParser(description=__doc__)
    inputs = arg.add_mutually_exclusive_group(required=True)
    inputs.add_argument("--request", type=Path, help="初测 JSON 文件")
    inputs.add_argument("--case", type=int, help="decisions.csv 中的 case_no")
    arg.add_argument("--max-id", type=int)
    args = arg.parse_args()
    row = None
    if args.request:
        row = read_measurement(json.loads(args.request.read_text(encoding="utf-8-sig")))
    high, records = load_records(args.max_id)
    a, _ = build_samples(records)
    row = row or request_from_case(a, args.case)
    with threadpool_limits(limits=1):
        result = propose(a, row)
    print(json.dumps(dict(max_id=high, **result), ensure_ascii=False, indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
