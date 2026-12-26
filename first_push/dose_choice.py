"""离线逐件建议。保留原比例是一个显式选项。"""
import numpy as np
import pandas as pd

from dose_features import band
from dose_metrics import EPS

COMMON = ["V1_LightGBM", "V1_ExtraTrees", "SharedRisk"]
SPECIAL = ["MidBoost", "LocalTilt", "ShapeResponse"]


def contrasts(state, options, model, mid_only):
    mid = options.df.between(26, 50)
    use = options[mid] if mid_only else options
    diff = pd.Series(np.nan, index=options.index)
    if use.empty:
        return diff
    rows = use.row.unique()
    x = state.loc[rows]
    # 不把同一颗的第二次测量当作另一个候选。
    original = model.score(x, use.drop_duplicates("row").ratio.to_numpy(),
                           use.drop_duplicates("row").value.to_numpy())
    alternative = model.score(state.loc[use.row], use.alt.to_numpy(), use.proposed.to_numpy())
    diff.loc[use.index] = alternative - pd.Series(original, index=rows).loc[use.row].to_numpy()
    return diff


def screen(options):
    scored = options.copy()
    mid = scored.df.between(26, 50)
    scored["votes"] = (scored[COMMON + SPECIAL] > EPS).sum(axis=1)
    scored["score_gap"] = scored[COMMON].mean(axis=1)
    scored["step"] = (scored.proposed - scored.value).abs()
    consensus = (scored.votes >= np.where(mid, 5, 3)) & (scored.SharedRisk > EPS)
    guard = np.where(scored.proposed > scored.value,
                     scored.weak > scored.flip, scored.weak < scored.flip)
    scored["reason"] = np.select(
        [scored.step <= 2, ~guard, ~consensus, scored.score_gap < .02],
        ["step_1_2", "direction_unclear", "disagree", "small_gap"], default="candidate")
    scored["accepted"] = scored.reason == "candidate"
    return scored


def decide(batch, options):
    fields = ["factory", "pos", "df", "ratio", "value"]
    out = batch[fields].copy()
    out["band"] = out.df.map(band)
    out["reason"] = np.where(out.df > 60, "above_060", "insufficient_history")
    out["chosen_ratio"], out["chosen_value"] = out.ratio, out.value
    out["options"] = 0
    if not options.empty:
        scored = screen(options)
        ranked = scored.sort_values(["accepted", "score_gap", "step", "support", "alt"],
                                    ascending=[False, False, True, False, True])
        best = ranked.drop_duplicates("row").set_index("row")
        out.loc[best.index, "reason"] = best.reason
        out.loc[best.index, "options"] = scored.groupby("row").size()
        change = best[best.accepted]
        out.loc[change.index, "chosen_ratio"] = change.alt
        out.loc[change.index, "chosen_value"] = change.proposed
        out = out.join(best[["alt", "proposed", "support", "days", "votes", "weak",
                             "flip", "score_gap"]])
    out["changed"] = out.value != out.chosen_value
    return out


def audit_selection(out, batch, pairs, month):
    """使用已匹配后件核对前件选出的指令。配对后的不同产品不能代表同一颗的另一种结果。"""
    for b, g in out.groupby("band"):
        changed = g[g.changed]
        aligned = pairs[pairs.i.isin(changed.index)]
        matched = aligned[aligned.i.map(changed.chosen_value) == aligned.v1]
        gain = matched.y1-matched.y0
        yield dict(month=month, band=b, n=len(g), passed=int(batch.loc[g.index].y.sum()),
                   supported=int((g.options > 0).sum()), changed=len(changed),
                   higher=int((changed.chosen_value > changed.value).sum()),
                   lower=int((changed.chosen_value < changed.value).sum()),
                   already_passed=int(batch.loc[changed.index].y.sum()),
                   matched=len(matched), fail_pass=int((gain > 0).sum()),
                   pass_fail=int((gain < 0).sum()))
