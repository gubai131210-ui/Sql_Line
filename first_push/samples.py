"""把一颗产品的首次测量和首次复测组成一条记录，长度量统一用百分之一工程单位。"""
import numpy as np
import pandas as pd

from source import FIELDS, POINTS

LIMIT = 16
MOVES = [f"move{i}" for i in range(6)]
START = pd.Timestamp("2026-09-01")


def command(df, ratio):
    # ratio 也放大 100 倍。整数除法避免 0.30 * 3.60 等小数的截断误差。
    return (df * ratio) // 200


def geometry(p):
    return np.abs(p[:, :6] - p[:, 6:]).max(axis=1)


def paired(rows):
    if rows.duplicated(["anon", "row_num"]).any():
        raise ValueError("同一序号重复，不能确认首推")
    first = rows[rows.row_num == 1].set_index("anon")
    second = rows[rows.row_num == 2].set_index("anon")
    second = second.reindex(first.index)
    a = first[FIELDS + POINTS].copy()
    a["end"] = second.time
    a["post_counter"] = second.cc
    a["gap"] = (a.end - a.time).dt.total_seconds()
    before, after = a[POINTS].to_numpy(float), second[POINTS].to_numpy(float)
    a["df"], a["post"] = geometry(before), geometry(after)
    a["valid"] = np.isfinite(after).all(axis=1) & (after >= 0).all(axis=1)
    a["valid"] &= np.isfinite(before).all(axis=1) & (before >= 0).all(axis=1)
    idx = a.pos.fillna(0).astype(int).to_numpy() - 1
    row = np.arange(len(idx))
    for name, table in [("direction", before), ("residual", after)]:
        a[name] = table[row, (idx + 6) % 12] - table[row, idx % 12]
    # 六个方向均以推动点为起点。变化量仅供训练段响应模型作为标签。
    for k, col in enumerate(MOVES):
        lo, hi = (idx + k) % 12, (idx + k + 6) % 12
        a[col] = (after[row, hi]-after[row, lo]) - (before[row, hi]-before[row, lo])
    return a


def build_samples(rows, *, include_key=False):
    a = paired(rows)
    rules = [
        ("before_start", a.time >= START),
        ("no_push_needed", a.df > LIMIT),
        ("missing_retest", a.end.notna()),
        ("points_invalid", a.valid),
        ("counter_not_one", a.cc == 1),
        ("retest_counter_outside_1_2", a.post_counter.isin([1, 2])),
        ("gap_outside_10_120_s", a.gap.between(10, 120)),
        ("max_mismatch", a.df == a.mx),
        ("direction_invalid", a.pos.between(1, 12) & (a.direction == a.df)),
        ("command_invalid", (a.ratio > 0) & (a.value > 0) & (a.value == command(a.df, a.ratio))),
    ]
    keep = pd.Series(True, index=a.index)
    counts = {"recognized_products": len(a)}
    for name, ok in rules:
        counts[name] = int((keep & ~ok).sum())
        keep &= ok
    # 多推研究只在内存中用匿名分组键关联后续记录，原有单推快照的列保持不变。
    a = a.loc[keep].sort_values("time", kind="stable").reset_index(drop=not include_key)
    a["y"] = (a.post <= LIMIT).astype(int)
    a["outcome"] = np.select(
        [a.y == 1, a.residual > LIMIT, a.residual < -LIMIT],
        ["pass", "same_side", "reverse_side"], default="other_diameter")
    counts["eligible"] = len(a)
    return a, counts
