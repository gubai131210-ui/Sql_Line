"""从本地汇总生成可离线打开的中文报告，不读取逐件数据。"""
import argparse
import json
from html import escape

import pandas as pd

from evaluate import output_dir

STYLE = """
:root{color:#173444;background:#edf3f5;font:16px/1.65 'Microsoft YaHei',sans-serif}
body{max-width:1090px;padding:24px;margin:auto}
header,section{padding:24px 30px;margin:0 0 20px;background:white;border-radius:12px}
header{background:#123747;color:white;border-top:5px solid #39cdb5}
h1,h2,h3,p{margin:5px 0 12px}h2{font-size:21px}h3{font-size:17px;color:#116e68}
em{font-style:normal;font-weight:bold;color:#933e13}
p{max-width:65em}small{opacity:.85}div{overflow:auto}
table{border-collapse:collapse;width:100%;white-space:nowrap;font-size:14px;font-variant-numeric:tabular-nums}
td,th{padding:6px 10px;text-align:right;border-bottom:1px solid #dce7ed}
td:first-child,th:first-child{text-align:left}th{background:#eef5f7}tr.good{background:#dcf7ee}
tr:hover{background:#f3f8fe}a{color:#a5f1e5;margin-right:22px;text-decoration:none}
@media print{body{padding:0}section{break-inside:avoid}header{color:#123747;background:white}nav{display:none}}
"""


def table(headers, rows, selected=""):
    titles = "".join(f"<th>{h}</th>" for h in headers)
    body = []
    for row in rows:
        style = ' class="good"' if row[0] == selected else ""
        cells = "".join(f"<td>{escape(str(x))}</td>" for x in row)
        body.append(f"<tr{style}>{cells}</tr>")
    return f"<div><table><thead><tr>{titles}</tr></thead><tbody>{''.join(body)}</tbody></table></div>"


def overview(test, policy):
    groups = test.groupby("model")
    losses = (test.brier * test.n).groupby(test.model).sum() / groups.n.sum()
    ordered = losses.sort_values()
    rows = [(name, *(f"{x:.4f}" for x in test[test.model == name].brier), f"{v:.4f}")
            for name, v in ordered.items()]
    header = ["模型", *test.month.unique(), "按颗数加权"]
    info = table(header, rows, ordered.index[0])
    flags = [(r.month, r.chosen, r.n, r.supported, r.flagged, r.higher, r.lower)
             for r in policy.itertuples()]
    candidates = table(["测试月", "验证段选出", "首推", "有可比档", "候选", "偏大", "偏小"], flags)
    return f"""<section><h2>谁能更准确地预测首推合格概率？</h2>
    <p>Brier 分数是概率预测的均方误差，越小越好。绿色行标记三个测试窗口合并后的最低误差。</p>
    {info}</section><section><h2>哪些记录值得复核？</h2>{candidates}
    <p>只比较同厂、同点、相近偏差且已有历史记录的修正值。偏大、偏小指候选相对已执行值的方向。
    <em>候选数不能换算成减少的推动次数。</em></p></section>"""


def comparison(test):
    def weighted(g, field, count):
        n = g[count].sum()
        return f"{(g[field] * g[count]).sum() / n:.1%}" if n else "—"

    checks = [("rank_score", "discordant"), ("near_score", "near_n"),
              ("small_score", "small_n"), ("mid_score", "mid_n"),
              ("mid_near_score", "mid_near_n")]
    ref = test.drop_duplicates("month")
    counts = [int(ref[n].sum()) for _, n in checks]
    header = ["方案"] + [f"{label} · {n}" for label, n in zip(
        ["总计", "相近修正值", "0.17～0.25", "0.26～0.50", "中段且相近"], counts)]
    rows = [(name, *(weighted(g, f, n) for f, n in checks)) for name, g in test.groupby("model")]
    rows.append(("始终选大", "—", *(weighted(ref, f.replace("_score", "_larger"), n)
                                 for f, n in checks[1:])))
    return f"""<section><h2>候选比例能排对顺序吗？</h2>
    <p>仅比较同厂、同点、同初始最大差且相隔 24 小时内的两颗产品。两个修正值不同，一颗过、一颗未过。
    用前件的输入评价两个比例。合格者分数更高得 1 分，同分得半分。列标题标出配对数，各列有重叠。</p>
    {table(header, rows)}
    <p>相近指修正值相对前件的变化不超过 15%。始终选大是方向对照，始终选小的得分等于 100% 减去该列数值。
    <em>排序得分不是首推合格率。</em></p></section>"""


def panel(block, bands, choice):
    m = choice.month
    best = block.loc[block.model == choice.chosen].iloc[0]
    rows = [(r.model, f"{r.brier:.4f}", f"{r.auc:.4f}", f"{r.avg_prob:.1%}",
             f"{r.rank_score:.1%}", f"{r.near_score:.1%}", f"{r.mid_score:.1%}")
            for r in block.sort_values("brier").itertuples()]
    results = table(["模型", "Brier ↓", "AUC ↑", "平均预测", "所有配对", "相近修正值", "中偏差段"],
                    rows, choice.chosen)
    groups = [(r.key, r.n, r.pass_n, f"{r.pass_rate:.1%}", f"{r.avg_prob:.1%}", f"{r.brier:.4f}")
              for r in bands[bands.model == choice.chosen].itertuples()]
    detail = table(["最大差 ×100", "样本", "首推合格", "实际合格率", "平均预测", "Brier"], groups)
    return f"""<section id="m{m}"><h2>{m}　首推合格 {best.pass_n:,} / {best.n:,} · {best.pass_rate:.2%}</h2>
    <h3>按当月 8～14 日的 Brier 选出 {escape(choice.chosen)}</h3>{results}
    <p>后三列是异结果配对的排序得分，平局按半分计。共 {best.discordant} 对，修正值差在 15% 内有
    {best.near_n} 对，中偏差 0.26～0.50 有 {best.mid_n} 对。始终选较大修正值在中偏差段得分
    {best.mid_larger:.1%}，始终选较小值得分 {1-best.mid_larger:.1%}。</p>
    <h3>选出模型在各偏差段的表现</h3>{detail}
    <p>前件候选修正值恰好在后件执行的配对有 {choice.matched} 对，其中前件未过、后件过的有
    {choice.fail_pass} 对，反向有 {choice.pass_fail} 对。两颗产品的形状和材料可能不同，不能推断改参收益。</p></section>"""


def render(folder):
    audit = json.loads((folder / "snapshot.json").read_text(encoding="utf-8"))
    data = pd.read_csv(folder / "metrics.csv")
    test = data[data.part == "test"]
    segments = pd.read_csv(folder / "segments.csv")
    policy = pd.read_csv(folder / "policy.csv")
    links = "".join(f'<a href="#m{m}">{m}</a>' for m in test.month.unique())
    sections = [overview(test, policy), comparison(test)]
    for r in policy.itertuples():
        subset = (segments.month == r.month) & (segments.field == "band")
        sections.append(panel(test[test.month == r.month], segments[subset], r))
    page = f"""<!doctype html><html lang="zh-CN"><meta charset="utf-8">
    <meta name="viewport" content="width=device-width, initial-scale=1">
    <title>定子整形 · 首推验证</title><style>{STYLE}</style><body><header>
    <small>定子同心度整形　 /　离线回放　 /　SQL 快照上限 {audit['max_id']}</small>
    <h1>第一次推动后，六组能否同时合格？</h1>
    <p>筛选出 {audit['counts']['eligible']:,} 颗首推样本。首次复测最大对径差 ≤ 0.16 计为合格。
    每月 15 日起用于测试，最后一笔有效复测时间为 {escape(audit['last_eligible'])}。</p>
    <nav>{links}</nav></header>{''.join(sections)}
    <section><h2>如何理解这些结果</h2>
    <p>概率预测使用历史实际执行的比例。配对检验使用不同产品，只能判断排序与观测是否一致。
    逐件校准对同一颗的各候选加相同的对数几率偏置，不能改变它们的先后顺序。
    11 月、12 月参与过方法探索。未来新批次仍需独立验证。未写入 PLC，未改变生产参数。</p></section>
    </body></html>"""
    (folder / "report.html").write_text(page, encoding="utf-8")


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--out", default="latest")
    render(output_dir(cli.parse_args().out))
