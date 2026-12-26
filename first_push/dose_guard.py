"""把配对排序实验与可逐件复算的建议明确分开。"""
import numpy as np
import pandas as pd

from dose_choice import COMMON, SPECIAL, contrasts, decide, screen
from dose_features import band
from dose_metrics import EPS
from dose_support import CONTEXT, comparable

# 仅用于离线筛查。先保留历史动作，再要求多个方向独立检查。
RISK_GATE = .70
REQUIRED_GAIN = .025
EVIDENCE = ["alt", "proposed", "support", "days", *CONTEXT, "votes", "base_guard", "guard",
            "weak", "flip", "weak_alt", "flip_alt", "score_gap", "joint", "joint_alt", "reverse",
            "reverse_alt", "excess", "excess_alt", "gain_score", *COMMON, *SPECIAL]


def add_scores(name, model, state, options):
    if options.empty:
        return
    if name in COMMON + SPECIAL:
        options[name] = contrasts(state, options, model, name in SPECIAL)
    if name == "SharedRisk":
        for field, suffix in [("value", ""), ("proposed", "_alt")]:
            weak, flip = model.risks.components(state.loc[options.row], options[field].to_numpy())
            options["weak"+suffix], options["flip"+suffix] = weak, flip
    if name == "Transfer":
        mid = options.df.between(26, 50)
        use = options[mid]
        for field, suffix in [("value", ""), ("proposed", "_alt")]:
            keys = ["joint"+suffix, "reverse"+suffix, "excess"+suffix]
            options[keys] = np.nan
            if not use.empty:
                metrics = model.distribution(state.loc[use.row], use[field].to_numpy())
                options.loc[mid, keys] = metrics


def conditions(scored, threshold=RISK_GATE):
    mid = scored.df.between(26, 50)
    up = scored.proposed > scored.value
    conflict = (scored.weak + scored.flip > 1) | (scored.weak_alt + scored.flip_alt > 1)
    high_risk = np.where(up, scored.weak, scored.flip) >= threshold
    supports = (scored[["LocalTilt", "ShapeResponse", "V1_ExtraTrees"]] > EPS).sum(axis=1)
    # 跨方向收益需兼顾超差程度。要求增加指令时反向超差不能显著恶化。
    improvement = (scored.joint_alt-scored.joint >= REQUIRED_GAIN-1e-8)
    improves = improvement & (scored.excess_alt < scored.excess)
    reverse_ok = ~up | (scored.reverse_alt <= .05)
    direction_ok = (supports >= 2) & (scored.ShapeResponse > EPS)
    mask = [conflict, ~scored.accepted, ~high_risk, mid & ~direction_ok,
            mid & ~reverse_ok, mid & ~improves]
    reasons = ["risk_conflict", scored.reason, "original_not_high_risk",
               "shape_disagrees", "reverse_risk", "no_joint_gain"]
    return np.select(mask, reasons, default="candidate")


def rank_options(options, threshold=RISK_GATE, *, context=False):
    scored = screen(options)
    scored["guard"] = conditions(scored, threshold)
    scored["base_guard"] = scored.guard
    if context:
        missing = (scored.guard == "candidate") & ~comparable(scored)
        scored.loc[missing, "guard"] = "no_similar_history"
    scored["eligible"] = scored.guard == "candidate"
    scored["gain_score"] = (scored.joint_alt-scored.joint).fillna(scored.score_gap)
    # 多个修正值得分相近时，优先选离原动作最近的一档。
    eligible = scored.gain_score.where(scored.eligible)
    ceiling = eligible.groupby(scored.row).transform("max")
    scored["close"] = scored.eligible & (scored.gain_score >= ceiling - .025 - EPS)
    scored["base_ok"] = scored.base_guard == "candidate"
    # 若全部候选被工况筛掉，证据仍指向初筛首选，便于查明它被排除的原因。
    base = scored.gain_score.where(scored.base_ok).groupby(scored.row).transform("max")
    scored["rejected_top"] = ~scored.eligible & scored.base_ok & (scored.gain_score >= base-.025-EPS)
    order = ["eligible", "close", "rejected_top", "base_ok", "accepted", "step", "gain_score", "support", "alt"]
    return scored.sort_values(order, ascending=[False]*5 + [True, False, False, True],
                              kind="stable")


def cautious(batch, options, threshold=RISK_GATE, *, context=False):
    fields = ["factory", "pos", "df", "ratio", "value"]
    out = batch[fields].copy()
    out["band"] = out.df.map(band)
    out["reason"] = np.where(out.df > 60, "above_060", "insufficient_history")
    out["chosen_ratio"], out["chosen_value"] = out.ratio, out.value
    out["options"] = 0
    if not options.empty:
        ranked = rank_options(options, threshold, context=context)
        best = ranked.drop_duplicates("row").set_index("row")
        out.loc[best.index, "reason"] = best.guard
        out.loc[best.index, "options"] = ranked.groupby("row").size()
        change = best[best.eligible]
        out.loc[change.index, "chosen_ratio"] = change.alt
        out.loc[change.index, "chosen_value"] = change.proposed
        fields = [k for k in EVIDENCE if k not in COMMON + SPECIAL + ["guard", "base_guard"]]
        out = out.join(best[[k for k in fields if k in best]])
    out["changed"] = out.value != out.chosen_value
    return out


def controls(batch, options):
    # 所有筛查策略都使用相同的可选集合。数值较大并无现场工艺含义。
    unchanged = decide(batch, options.iloc[0:0])
    unchanged["options"] = options.groupby("row").size().reindex(batch.index, fill_value=0)
    yield "retain", unchanged
    higher = options[options.proposed > options.value]
    for name, smallest in [("largest", False), ("next_up", True)]:
        ref = unchanged.copy()
        chosen = higher.sort_values("proposed", ascending=smallest).drop_duplicates("row")
        chosen = chosen.set_index("row")
        ref.loc[chosen.index, "chosen_value"] = chosen.proposed
        ref.loc[chosen.index, "chosen_ratio"] = chosen.alt
        ref["changed"] = ref.chosen_value != ref.value
        yield name, ref
    yield "loose", decide(batch, options)
    for gate in [.60, RISK_GATE, .80]:
        yield f"gate{int(gate*100)}", cautious(batch, options, gate)
    if options.empty or set(CONTEXT) <= set(options):
        yield "context", cautious(batch, options, context=True)
