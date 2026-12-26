"""事后按偏差段分解小幅调参空间。只用复测作为解释，不做动作推荐。"""
import numpy as np
import pandas as pd

from dose_support import comparable
from samples import LIMIT

POST = [f"post_df{k+1}" for k in range(6)]


def available_step(cases, opts):
    values = cases.set_index("case_no").value
    step = (opts.proposed - opts.case_no.map(values)).abs()
    use = (step >= 3) & comparable(opts)
    largest = step[use].groupby(opts.case_no[use]).max()
    return cases.case_no.map(largest).fillna(0).to_numpy()


def explain_bounds(cases, opts):
    """最有利的方向也无法超过 β × |Δv|。忽略各方向耦合，未被排除仍可能失败。"""
    rows = cases[["case_no", "month", "df", "part", "value", "changed"]].copy()
    rows["lower"] = ((rows.df.mul(100).round().astype(int)-26)//5)*5+26
    rows["n"] = 1
    rows["excess"] = np.maximum(0, cases[POST].max(axis=1).mul(100).round().astype(int)-LIMIT)
    rows["failed"] = rows.excess > 0
    rows["limit"] = (rows.value.astype(int)*15)//100
    rows["available"] = available_step(cases, opts)
    if (rows.available > rows.limit).any():
        raise ValueError("历史候选超过修正值变化限制")
    for strength in [25, 50, 75]:
        rows[f"far{strength}"] = rows.excess*100 > rows.limit*strength
    close = rows.failed & ~rows.far75
    rows["missing"] = close & (rows.available == 0)
    rows["too_small"] = close & (rows.available > 0) & (rows.excess*100 > rows.available*75)
    rows["possible"] = rows.failed & (rows.excess*100 <= rows.available*75)
    cols = ["far75", "missing", "too_small", "possible"]
    if not rows[cols].sum(axis=1).eq(rows.failed.astype(int)).all():
        raise ValueError("模拟分层未覆盖全部原动作失败")
    return rows


def aggregate_bounds(cases, opts):
    rows = explain_bounds(cases, opts)
    cols = ["n", "failed", "changed", "far25", "far50", "far75", "missing", "too_small", "possible"]
    output = []
    for month in [None, *sorted(rows.month.unique())]:
        part = rows if month is None else rows[rows.month == month]
        grouped = part.groupby(["part", "lower"])[cols].sum().reset_index()
        grouped["month"] = month or "all"
        output.append(grouped)
    return pd.concat(output, ignore_index=True)
