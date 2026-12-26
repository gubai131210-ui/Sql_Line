"""以第一阶段合格的首推样本作固定分母，按时序追到首次达标或第 5 推。"""
import numpy as np
import pandas as pd

from evaluate import FOLDS
from samples import LIMIT, MOVES, build_samples, command, geometry
from source import POINTS

MAX_PUSH = 5
Z = [f"z{i}" for i in range(6)]


def time_part(begin, end):
    """首次复测必须落在同一评价窗内，后续推次允许跨班或跨月。"""
    def block(t):
        slot = np.select([t.dt.day <= 7, t.dt.day <= 14], ["check", "valid"], default="test")
        return pd.Series(slot, index=t.index)

    part = block(begin)
    crossed = begin.dt.to_period("M").ne(end.dt.to_period("M")) | part.ne(block(end))
    return part.mask(crossed, "boundary")


def series(rows):
    first, counts = build_samples(rows, include_key=True)
    initial = first[["anon", "time", "df", "y", "end", "pos"]].copy()
    initial.columns = ["anon", "started", "initial", "first_pass", "first_end", "first_pos"]
    initial["case_no"] = initial.index + 1
    initial["month"] = initial.started.dt.strftime("%Y-%m")
    initial["part"] = time_part(initial.started, initial.first_end)
    initial.loc[~initial.month.isin(FOLDS), "part"] = "train"
    # 留六次测量，等于初测和最多五次复测。完整 SN 只在 SQL 端分组。
    frame = rows.loc[rows.row_num <= MAX_PUSH+1].merge(initial, on="anon", validate="many_to_one")
    frame = frame.sort_values(["case_no", "row_num"]).drop(columns=["anon", "torque"])
    frame = frame.reset_index(drop=True).rename(columns={"row_num": "step"})
    return frame, counts


def aligned(p, pos):
    """保留方向，后一次测量仍以本次推点作起点。"""
    offsets = (pos[:, None]-1+np.arange(12)) % 12
    ordered = np.take_along_axis(p, offsets, axis=1)
    return ordered[:, 6:]-ordered[:, :6]


def transitions(frame):
    a = frame.copy()
    after = a.groupby("case_no", sort=False)[POINTS + ["time", "cc"]].shift(-1)
    a["end"], a["next_cc"] = after.time, after.cc
    a["gap"] = (a.end-a.time).dt.total_seconds()
    p, q = a[POINTS].to_numpy(float), after[POINTS].to_numpy(float)
    a["df"], a["post"] = geometry(p), geometry(q)
    a["average"] = p.mean(axis=1)
    point = a.pos.fillna(1).to_numpy(int)
    z, post = aligned(p, point), aligned(q, point)
    a[Z], a[MOVES] = z, post-z
    a["residual"] = post[:, 0]
    a["y"] = (a.post <= LIMIT).astype(int)
    finite = np.isfinite(q).all(axis=1) & (q >= 0).all(axis=1)
    # 指令缺陷不抹掉真实复测，单独限制能进入动作模型的记录。
    counts = (a.cc == a.step) & ((a.next_cc == a.step) | (a.next_cc == a.step+1))
    a["link"] = (a.df > LIMIT) & finite & (a.gap > 0) & counts
    a["point_ok"] = a.pos.between(1, 12) & (a.mx == a.df) & (z[:, 0] == a.df)
    a["action_ok"] = (a.ratio > 0) & (a.value > 0) & (a.value == command(a.df, a.ratio))
    a["delayed"] = ~a.gap.between(10, 30)
    return a


def first_episode(a):
    g = a.groupby("case_no", sort=False)
    a["connected"] = g.link.cummin().astype(bool)
    a["known"] = a.connected & (a.step <= MAX_PUSH)
    # 遇到首次达标、断链或回站时就停止。这一推的标签不能参与选择本次指令。
    prior = a["connected"].groupby(a.case_no).shift(1, fill_value=True)
    active = (a.step <= MAX_PUSH) & (a.df > LIMIT) & prior
    b = a.loc[active].copy()
    b["clean_one"] = b.known & ~b.delayed & b.point_ok & b.action_ok & (b.step < MAX_PUSH)
    b["clean"] = b.groupby("case_no").clean_one.cummin().astype(bool)
    b["prior_clean"] = b.groupby("case_no").clean.shift(1, fill_value=True).astype(bool)
    # 第五推是否发生过报警在表中没有逐笔标识，全部仅做历史描述。
    b["before_ok"] = b.prior_clean & b.point_ok & b.action_ok & (b.cc == b.step)
    return b


def previous_info(b):
    g = b.groupby("case_no", sort=False)
    prior_pos = g.pos.shift()
    dif = (b.pos-prior_pos) % 12
    b["direction"] = np.select([b.step == 1, dif == 0, dif == 6],
                               ["first", "same", "opposite"], default="other")
    for key in ["df", "value", "ratio", "pos", "residual"]:
        b["prev_"+key] = g[key].shift().fillna(0)
    b["gain"] = -b.move0 / b.value.replace(0, np.nan)
    b["prev_gain"] = g.gain.shift().fillna(0)
    b["drop"] = np.where(b.step == 1, 0., b.prev_df-b.df)
    b["movement"] = np.linalg.norm(b[MOVES].to_numpy(), axis=1)
    b["prev_movement"] = g.movement.shift().fillna(0)
    b["outcome"] = np.select(
        [~b.known, b.y == 1, b.residual > LIMIT, b.residual < -LIMIT],
        ["unknown", "pass", "same_side", "reverse_side"], default="other_diameter")
    return b


def make_cycles(rows):
    frame, counts = series(rows)
    steps = previous_info(first_episode(transitions(frame)))
    start = steps[steps.step == 1]
    if len(start) != counts["eligible"] or not start.first_pass.eq(start.y).all() or not start.known.all():
        raise ValueError("完整轨迹与首推分母或首次实测不一致")
    order = steps.sort_values(["time", "case_no", "step"], kind="stable")
    return order.reset_index(drop=True), counts


def case_table(a):
    first = a[a.step == 1].set_index("case_no")
    fields = ["started", "month", "part", "factory", "first_pos", "initial", "first_pass"]
    cases = first[fields].copy()
    passed = a[a.known & (a.y == 1)].set_index("case_no")
    cases["passed_at"] = passed.step
    cases["known_steps"] = a[a.known].groupby("case_no").step.max()
    cases["unknown"] = cases.passed_at.isna() & (cases.known_steps < MAX_PUSH)
    cases["failed_at_cap"] = cases.passed_at.isna() & ~cases.unknown
    cases["delayed"] = a[a.known].groupby("case_no").delayed.any()
    cases["clean_pass"] = passed.step.where(passed.clean)
    cases["finished"] = passed.end
    cases["elapsed"] = (cases.finished-cases.started).dt.total_seconds()
    return cases.sort_index()


def focus(a):
    return a.initial.between(26, 50)


def main_rows(a):
    return (a.part == "test") & focus(a)


def summarize_cases(cases):
    mid = cases[focus(cases)]
    for region, source in [("focus", mid), ("all", cases)]:
        for (part, month), group in source.groupby(["part", "month"]):
            yield dict(region=region, part=part, month=month, **totals(group))
        main = source[source.part == "test"]
        if len(main):
            yield dict(region=region, part="test", month="all", **totals(main))
    main = mid[mid.part == "test"]
    for key, group in main.groupby((main.initial-26)//5):
        yield dict(region="df", part="test", month="all", lower=int(key*5+26), **totals(group))


def totals(cases):
    out = dict(n=len(cases), unknown=int(cases.unknown.sum()), failed5=int(cases.failed_at_cap.sum()),
               delayed=int(cases.delayed.sum()), rapid_pass=int(cases.clean_pass.notna().sum()))
    for step in range(1, MAX_PUSH+1):
        count = cases.passed_at == step
        out[f"pass{step}"] = int(count.sum())
        out[f"cum{step}"] = int((cases.passed_at <= step).sum())
        out[f"rate{step}"] = out[f"cum{step}"]/len(cases)
    if out["cum5"]+out["unknown"]+out["failed5"] != len(cases):
        raise ValueError("逐颗统计分母不一致")
    return out
