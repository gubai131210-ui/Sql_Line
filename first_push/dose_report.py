"""将一次完整的首推实验转换为本地自包含报告和中文复核清单，无需联网。"""
import argparse
import json
from pathlib import Path

import numpy as np
import pandas as pd

from evaluate import output_dir
from dose_bounds import POST, aggregate_bounds

TEMPLATE = Path(__file__).with_name("dose_dashboard.html")
POINTS = [f"p{k+1}" for k in range(12)]
CASE = ["case_no", "measured", "part", "month", "factory", "pos", "df", "value", "ratio",
        "explore_ratio", "gate70", "chosen_ratio", "chosen_value", "recent_ratio", "recent",
        "agree", "benefit_ratio", "benefit", "reason", "actual_outcome", "observed_at_original", *POINTS, *POST]
OPTION = ["case_no", "alt", "proposed", "support", "days", "near_original", "near_alt",
          "days_original", "days_alt", "common_days", "votes", "guard", "joint", "joint_alt",
          "weak", "flip", "effective_n", "recent_base", "recent_alt", "worst_gain", "recent_ok",
          "cross_score", "benefit_ok"]
OUTCOME = {"pass": "合格", "same_side": "原直径同向超差",
           "reverse_side": "原直径反向超差", "other_diameter": "其他直径超差"}


def read_table(folder, name):
    try:
        return pd.read_csv(folder/f"{name}.csv")
    except pd.errors.EmptyDataError:
        return pd.DataFrame()


def records(table):
    return json.loads(table.to_json(orient="records", double_precision=8, force_ascii=False))


def compact(table, fields):
    values = table[fields].to_json(orient="values", double_precision=6, force_ascii=False)
    return dict(fields=fields, rows=json.loads(values))


def check_rows(cases, options):
    if cases.case_no.duplicated().any() or options.duplicated(["case_no", "proposed"]).any():
        raise ValueError("发现重复样本或候选修正值")
    integer = (cases.df*100).round().astype(int)
    if not (integer.between(26, 50)).all():
        raise ValueError("报告仅覆盖重点区间")
    if not np.array_equal(cases[POST].max(axis=1) <= .16, cases.observed_at_original.astype(bool)):
        raise ValueError("原指令合格标签错误")
    valid = options[options.guard == "candidate"]
    chosen = cases[cases.value != cases.chosen_value]
    links = chosen.merge(valid, how="left", left_on=["case_no", "chosen_value", "chosen_ratio"],
                         right_on=["case_no", "proposed", "alt"], indicator=True)
    if not (links._merge == "both").all():
        raise ValueError("逐件建议与可选比例不一致")
    held = cases.loc[cases.reason == "no_similar_history"]
    if not (held.gate70 == held.proposed).all():
        raise ValueError("被排除的初筛比例与说明不符")
    if cases["options"].sum() != len(options):
        raise ValueError("可选项数量不一致")


def export_review(cases, folder):
    selected = cases[(cases.part == "test") & (cases.chosen_value != cases.value)].copy()
    selected["双方法同值"] = np.where(selected.agree != selected.value, "是", "否")
    selected["三方法同值"] = np.where((selected.agree == selected.benefit)
                                   & (selected.agree == selected.chosen_value), "是", "否")
    selected["原比例实测"] = selected.actual_outcome.map(OUTCOME)
    selected["原比例复测最大差"] = selected[POST].max(axis=1)
    selected["候选结果"] = "未执行，未知"
    selected = selected.sort_values(["三方法同值", "双方法同值", "measured"], ascending=False)
    names = dict(case_no="快照样本号", measured="初测时间", factory="厂别", pos="点号",
                 df="初始最大差", ratio="原比例", value="原修正值", explore_ratio="初筛比例",
                 chosen_ratio="离线候选比例", chosen_value="候选修正值", recent_ratio="近期法比例",
                 benefit_ratio="跨线法比例",
                 near_original="原比例相似数", days_original="原比例天数", near_alt="候选相似数",
                 days_alt="候选天数", common_days="两档同日出现天数", votes="支持票数")
    fields = [*names, "双方法同值", "三方法同值", "原比例实测", "原比例复测最大差", "候选结果"]
    selected[fields].rename(columns=names).to_csv(folder/"重点复核.csv", index=False, encoding="utf-8-sig")


def summarize_forward(data):
    if data.empty:
        return []
    if "control_y" not in data:
        data["control_y"] = np.nan
    data["gain"] = data.other_y > data.y
    data["loss"] = data.other_y < data.y
    data["controlled_gain"] = data.other_y > data.control_y
    data["controlled_loss"] = data.other_y < data.control_y
    grouped = data.groupby(["part", "method", "month"])
    summary = grouped.agg(n=("case_no", "size"), gain=("gain", "sum"), loss=("loss", "sum"),
                          controlled=("control_y", "count"), c_gain=("controlled_gain", "sum"),
                          c_loss=("controlled_loss", "sum"))
    return records(summary.reset_index())


def compose(folder):
    audit = json.loads((folder/"snapshot.json").read_text(encoding="utf-8"))
    data = read_table(folder, "decisions")
    cases = data[data.band == 1].sort_values("case_no", ascending=False)
    opts = read_table(folder, "options")
    opts = opts[opts.case_no.isin(cases.case_no)]
    check_rows(cases, opts)
    report = dict(info=audit, cases=compact(cases, CASE), options=compact(opts, OPTION))
    bounds = aggregate_bounds(cases, opts)
    bounds.to_csv(folder/"bounds.csv", index=False)
    report["bounds"] = records(bounds)
    for key in ["ranking", "uncertainty", "position_gaps", "common_cells", "noise",
                "paired_steps", "forecast", "sensitivity"]:
        report[key] = records(read_table(folder, key))
    report["forward"] = summarize_forward(read_table(folder, "forward"))
    report["policy"] = records(read_table(folder, "policy").query("band == 1"))
    report["diagnostics"] = records(read_table(folder, "diagnostics").query("by == 'all'"))
    export_review(cases, folder)
    return report


def render(report):
    payload = json.dumps(report, ensure_ascii=False, separators=(",", ":"), allow_nan=False)
    payload = payload.replace("<", r"\u003c").replace(">", r"\u003e").replace("&", r"\u0026")
    template = TEMPLATE.read_text(encoding="utf-8")
    if template.count("__DATA_JSON__") != 1:
        raise ValueError("报告模板缺少唯一的数据插入点")
    return template.replace("__DATA_JSON__", payload)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", default="dose")
    args = parser.parse_args()
    folder = output_dir(args.out)
    html = render(compose(folder))
    (folder/"report.html").write_text(html, encoding="utf-8")
    print(folder/"report.html")


if __name__ == "__main__":
    main()
