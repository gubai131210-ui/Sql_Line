"""不联网的逐件比例验证测试。"""
import numpy as np
import pandas as pd
import pytest

from dose_choice import COMMON, SPECIAL, audit_selection, decide, screen
from dose_bounds import aggregate_bounds, explain_bounds
from dose_features import projected_intervals, split_failures, state_features, supported_set
from dose_guard import cautious, controls
from dose_metrics import compare, diagnostics, mark_supported, order, stratified_bootstrap, summarize
from dose_models import RecentResponse, projected_margin
from dose_projection import COS, axial_window, overlap_geometry, predictors, robust_slope
from dose_recent import RecentTransfer, benefit_filter, crossing_margin, recent_filter, recent_policy
from dose_replay import actual_diameters, first_week, noise_table
from dose_sensitivity import ForwardMatches, simulated_effects
from dose_diagnostics import position_gaps
from dose_single import hundredth, prepare, propose, read_measurement, request_from_case
from dose_report import POST, check_rows, render, summarize_forward
from dose_replay import run_folder
from dose_support import CONTEXT, SupportIndex, comparable
from features import features
from samples import MOVES, command
from test_first_push import make, sample


def states(*groups):
    a = make(*groups)
    x, _ = features(a)
    return a, state_features(a, x)


def test_intersection_exact_and_immovable():
    z = np.array([[30., 24, 0, 0, 0, 0]]*3)
    move = np.array([[-30., -24, 0, 0, 0, 0], [-30., 0, 0, 0, 0, 0],
                     [-30., -1, 0, 0, 0, 0]])
    lo, hi = projected_intervals(z, move, np.array([60., 60., 60.]))
    np.testing.assert_allclose([lo[0], hi[0]], [28, 92])
    assert lo[1] > hi[1] and lo[2] > hi[2]


@pytest.mark.parametrize("pos", range(1, 13))
def test_projected_label_matches_executed_command(pos):
    a, s = states(sample(1, after=16, pos=pos), sample(2, after=-17, pos=pos),
                  sample(3, after=0, other=17, pos=pos))
    z = s[["df", "diff1", "diff2", "diff3", "diff4", "diff5"]].to_numpy()
    v = a.value.to_numpy()
    lo, hi = projected_intervals(z, a[MOVES].to_numpy(), v)
    assert ((v >= lo-1e-8) & (v <= hi+1e-8)).tolist() == a.y.astype(bool).tolist()
    weak, flip = split_failures(s, a)
    assert weak.tolist() == [False, False, True]
    assert flip.tolist() == [False, True, False]


def test_no_future_or_same_time_and_no_post_inputs():
    a, s = states(sample(1, gap=120), sample(2), sample(3), sample(4), sample(5, pos=2),
                  sample(6, before=20))
    assert s.count30.tolist() == [0, 0, 1, 3, 0, 0]
    assert not set(s) & set(MOVES + ["post", "ratio", "value", "y", "torque", "gap"])
    alt = a.copy()
    alt.loc[0, ["move0", "residual", "y"]] = [-60, -30, 0]
    changed = state_features(alt, features(alt)[0])
    pd.testing.assert_frame_equal(s.iloc[:3], changed.iloc[:3])
    assert changed.loc[3, "flip30"] > s.loc[3, "flip30"]


def option(**extra):
    base = dict(row=0, df=30, ratio=360, value=54, alt=400, proposed=60,
                support=40, days=4, weak=.6, flip=.02)
    base.update({name: .1 for name in COMMON+SPECIAL})
    return {**base, **extra}


@pytest.mark.parametrize("attrs,expected", [
    ({}, "candidate"), ({"proposed": 56}, "step_1_2"), ({"weak": .01}, "direction_unclear"),
    ({"MidBoost": -.1, "ShapeResponse": -.1}, "disagree"),
    ({"V1_LightGBM": .001, "V1_ExtraTrees": .001, "SharedRisk": .001}, "small_gap")])
def test_vote_thresholds(attrs, expected):
    assert screen(pd.DataFrame([option(**attrs)])).reason.iloc[0] == expected


def test_no_outcome_in_selection():
    a, s = states(sample(1), sample(2, after=17))
    a.loc[1, ["value", "ratio"]] = [60, 400]
    options = pd.DataFrame([option()])
    output = decide(a, options)
    assert output.chosen_ratio.tolist() == [400, 400]
    pd.testing.assert_frame_equal(output, decide(a.assign(y=1-a.y), options))
    item = list(audit_selection(output, a, compare(a, s), "month"))[0]
    assert item["pass_fail"] == 1 and item["already_passed"] == 1


def test_daily_support_and_rounding():
    a = make(*(sample(i) for i in range(31)))
    start = pd.Timestamp("2026-11-15")
    a.loc[:29, "time"] -= pd.to_timedelta(np.tile([1, 2], 15), unit="D")
    a["end"] = a.time + pd.Timedelta(seconds=30)
    a.loc[10:19, "ratio"] = 400
    a.loc[20:29, "ratio"] = 401
    a["value"] = command(a.df, a.ratio)
    opts = supported_set(a, a.time >= start)
    assert opts.alt.tolist() == [400] and opts.proposed.tolist() == [60]
    a.loc[[19, 29], "end"] = start
    assert supported_set(a, a.time >= start).empty


def test_pairing_with_identical_scores_and_bootstrap():
    a, s = states(sample(1), sample(2, after=19))
    a.loc[1, ["ratio", "value"]] = [400, 60]
    p = compare(a, s)
    p["frozen"] = order(RecentResponse(), a, s, p)
    assert len(p) == 1 and p.frozen.iloc[0] == 0
    result = list(summarize(p, ["frozen"], "month", "test"))
    assert result[0]["score"] == .5
    assert list(stratified_bootstrap(p, ["frozen"]))[0]["vs_larger"] == .5
    assert noise_table(a, "month")["pairs"] == 0


def test_first_week_chronological_guards():
    t = pd.to_datetime(["2026-10-24 01:00", "2026-10-25 02:00", "2026-10-31 23:59",
                        "2026-11-01 01:00", "2026-11-07 23:59", "2026-11-08 01:00"])
    fold = first_week(pd.DataFrame(dict(time=t, end=t+pd.Timedelta(seconds=90))), "2026-11")
    assert [list(np.where(mask)[0]) for mask in fold.values()] == [[0], [1], [3]]


def test_projected_margin_includes_other_axis():
    _, s = states(sample(1))
    assert projected_margin(s, np.array([[-.5, .4, 0, 0, 0, 0]]), np.array([60]))[0] == -8


def guarded(**extra):
    fields = dict(weak=.8, flip=.03, weak_alt=.45, flip_alt=.04, joint=.1, joint_alt=.3,
                  reverse=.01, reverse_alt=.02, excess=6., excess_alt=4.)
    return option(**{**fields, **extra})


@pytest.mark.parametrize("overrides,reason", [
    ({}, "candidate"),
    ({"weak": .68}, "original_not_high_risk"),
    ({"weak": .98}, "risk_conflict"),
    ({"weak_alt": .99}, "risk_conflict"),
    ({"ShapeResponse": -.1}, "shape_disagrees"),
    ({"reverse_alt": .07}, "reverse_risk"),
    ({"excess_alt": 6.1}, "no_joint_gain"),
    ({"joint_alt": .11}, "no_joint_gain"),
])
def test_guard_reasons(overrides, reason):
    a = make(sample(1))
    out = cautious(a, pd.DataFrame([guarded(**overrides)]))
    assert out.reason.iloc[0] == reason
    assert out.chosen_ratio.iloc[0] == (400 if reason == "candidate" else 360)


def test_same_day_different_ratios_not_unique():
    a, s = states(sample(1), sample(2))
    a.loc[1, ["ratio", "value"]] = [400, 60]
    groups = [g for g in diagnostics(a, s, pd.Period("2026-11")) if g["by"] == "ratio"]
    assert len(groups) == 2 and all(g["one_cmd"] == 0 for g in groups)
    assert list(diagnostics(a, s, pd.Period("2027-11"))) == []


def test_closest_within_resolution_and_no_current_label_in_decision():
    a = make(sample(1))
    options = pd.DataFrame([guarded(), guarded(alt=380, proposed=57, joint_alt=.28)])
    out = dict(controls(a, options))
    assert out["gate70"].chosen_value.iloc[0] == 57
    assert out["largest"].chosen_value.iloc[0] == 60
    assert out["next_up"].chosen_value.iloc[0] == 57
    assert out["retain"].chosen_value.iloc[0] == 54
    pd.testing.assert_frame_equal(out["gate70"], cautious(a.assign(y=0), options))


def test_window_and_no_common_offset_leakage():
    z = np.stack([30*COS, 30*COS])
    z[1, 3] = 17
    lo, hi, possible = axial_window(z)
    assert lo[0] == 14 and hi[0] == 46 and possible.tolist() == [True, False]
    a, s = states(sample(1))
    elevated = s.copy()
    elevated[["average"]+[f"rel{k}" for k in range(12)]] += 8
    pd.testing.assert_frame_equal(predictors(s), predictors(elevated))
    assert robust_slope(a) == (.5, 0)
    assert len(overlap_geometry(a, s)) == 1


@pytest.mark.parametrize("pos", range(1, 13))
def test_recover_post_in_station_order(pos):
    a, s = states(sample(1, pos=pos, after=-12, other=19))
    post = actual_diameters(a, s)[0]
    assert post[(pos-1) % 6] == .12 and post[pos % 6] == .19
    assert (post > .16).sum() == 1


def test_support_uses_preceding_completed_days_and_geometry():
    a, s = states(*(sample(i) for i in range(12)))
    a.loc[:10, "end"] -= pd.to_timedelta([61, 60, 10, 1, 1, 5, 3, 1, 1, 6, 0], unit="D")
    a.loc[5:10, "ratio"] = 400
    s.loc[8, "average"] += 3.1
    s.loc[9, "diff4"] += 10
    support = SupportIndex(a, s)
    opts = pd.DataFrame([guarded(row=11)])
    support.attach(opts)
    assert opts[CONTEXT].values.tolist() == [[4, 3, 3, 3, 1]]
    assert comparable(opts).tolist() == [True]
    assert not comparable(opts.assign(near_alt=2)).any()
    assert not comparable(opts.assign(days_original=1)).any()
    assert cautious(a, opts, context=True).changed.sum() == 1
    no = cautious(a, opts.assign(near_alt=2), context=True)
    assert no.reason.iloc[-1] == "no_similar_history" and not no.changed.any()


def test_context_can_choose_second_action():
    a = make(sample(1))
    counts = dict(zip(CONTEXT, [8, 4, 4, 2, 1]))
    opts = pd.DataFrame([guarded(**{**counts, "days_alt": 1}),
                         guarded(alt=380, proposed=57, joint_alt=.22, **counts)])
    assert cautious(a, opts).chosen_value.iloc[0] == 60
    assert cautious(a, opts, context=True).chosen_value.iloc[0] == 57
    rejected = cautious(a, opts.assign(days_alt=1), context=True).iloc[0]
    assert rejected.reason == "no_similar_history" and rejected.chosen_value == 54
    assert rejected.alt == 400 and rejected.proposed == 60


def request(**overrides):
    data = dict(time="2026-11-15 00:03:00", factory="38", pos=1, ratio=3.60,
                points=[1.0]*6+[1.3]+[1.0]*5)
    return {**data, **overrides}


@pytest.mark.parametrize("bad", [dict(points=[]), dict(pos=7), dict(pos=True),
                                 dict(time=None), dict(time="2026-12-01T01:00Z"),
                                 dict(time="08:00"), dict(time="now"), dict(time="12/01/2026"),
                                 dict(time="2026-11-31 10:20:30"),
                                 dict(factory=37), dict(ratio=0), dict(y=1)])
def test_single_rejects_unsafe_or_future_fields(bad):
    with pytest.raises(ValueError):
        read_measurement(request(**bad))


@pytest.mark.parametrize("bad", ["nan", "inf", 3.605, -1, None])
def test_reject_invalid_precision(bad):
    with pytest.raises(ValueError):
        hundredth(bad)


def test_single_preparation_drops_unfinished_and_preserves_boundary():
    a = make(sample(1, gap=120), sample(2), sample(3), sample(4))
    row = read_measurement(request())
    assert row == request_from_case(a, 3) and row["value"] == 54
    history, split = prepare(a, row)
    assert len(history) == 2 and pd.isna(history.y.iloc[-1])
    assert not split["train"].any() and not split["cal"].any()
    assert propose(a, row)["reason"] == "insufficient_history"
    row = read_measurement(request(points=[1.0]*6+[1.16]+[1.0]*5))
    assert propose(a, row)["chosen_value"] == 0
    row = read_measurement(request(points=[1.0]*6+[1.61]+[1.0]*5))
    assert propose(a, row)["reason"] == "above_060"


def test_recent_transfer_excludes_pending_current_future():
    a, s = states(*(sample(i, after=18) for i in range(24)))
    a.loc[19, "end"] = a.loc[20, "time"]
    recent = RecentTransfer(a, s)
    assert recent.neighbors(20)[0].max() == 18
    q = recent.project(20, 60)
    assert q[0] >= 15 and np.all(q[1] > recent.project(20, 54)[1])
    a.loc[19:, MOVES] = 120
    np.testing.assert_allclose(RecentTransfer(a, s).project(20, 60)[1], q[1])
    s.loc[20, "average"] += 4
    assert RecentTransfer(a, s).project(20, 60)[0] == 0


def test_adaptive_uses_all_slopes_and_realizable_options():
    a, s = states(*(sample(i, after=18) for i in range(22)))
    opts = pd.DataFrame([guarded(row=20, **dict(zip(CONTEXT, [12, 3, 5, 2, 1])))])
    RecentTransfer(a, s).attach(opts)
    assert recent_filter(opts).all() and recent_policy(a, opts).chosen_value.loc[20] == 60
    assert benefit_filter(opts).all() and recent_policy(a, opts, benefit=True).chosen_value.loc[20] == 60
    assert not benefit_filter(opts.assign(common_days=0)).any()
    assert not benefit_filter(opts.assign(joint_alt=.11)).any()
    for k, value in [("worst_gain", .01), ("worst_reverse", .06), ("worst_excess_change", 0),
                     ("near_alt", 2), ("effective_n", 14), ("proposed", 56)]:
        assert not recent_filter(opts.assign(**{k: value})).any()


def test_forward_match_keeps_an_executed_alternative_once():
    a, s = states(sample(1, after=17), sample(2, after=18), sample(3), sample(4))
    a.loc[2:, ["ratio", "value"]] = [400, 60]
    s.loc[3, "average"] += 4
    choice = a.assign(chosen_value=60)
    seen = list(ForwardMatches(a, s).match(choice))
    assert len(seen) == 1 and seen[0]["other_case"] == 3 and seen[0]["case_no"] == 1
    a.y = 1-a.y
    assert list(ForwardMatches(a, s).match(choice))[0]["other_case"] == 3
    a.loc[2, "time"] += pd.Timedelta(days=3)
    a.loc[3, "time"] += pd.Timedelta(days=3)
    assert not list(ForwardMatches(a, s).match(choice))


def test_sensitivity_reports_opposite_outcomes_and_identity():
    a, s = states(sample(1, after=18), sample(2, after=-14), sample(3, after=0, other=19))
    policies = {"keep": a.assign(chosen_value=a.value), "increase": a.assign(chosen_value=60)}
    table = pd.DataFrame(simulated_effects(a, s, policies, "month", "test"))
    assert (table.loc[table.method == "keep", ["sim_new_pass", "sim_lost_pass", "sim_net"]] == 0).all().all()
    row = table[(table.method == "increase") & (table.slope == .5) & (table.angle == 0)].iloc[0]
    assert row.sim_new_pass == row.sim_lost_pass == row.sim_new_reverse == 1 and row.sim_net == 0


def test_point_gap_with_repeated_unit_has_equal_weight_per_shared_cell():
    a = make(sample(1), sample(2), sample(3, pos=2, after=18), sample(4, before=31, pos=2))
    gap = list(position_gaps(a))[0]
    assert gap["weight"] == 1 and gap["rate_a"] == 1 and gap["rate_b"] == 0


def test_crossing_penalizes_losses_and_sensitivity():
    base = np.ones((3, 2))*.45
    w = np.array([.5, .5])
    assert crossing_margin(base, base+.1, w) == pytest.approx(.1)
    assert crossing_margin(base, base-.1, w) == pytest.approx(-.2)
    assert crossing_margin(base, base+np.array([.3, -.1]), w) < 0
    assert np.isnan(crossing_margin(base, None, w))


def test_time_control_cannot_reuse_matching_rows():
    a, s = states(*(sample(i) for i in range(1, 6)))
    a.loc[[1, 3], ["ratio", "value"]] = [400, 60]
    choice = a.assign(chosen_value=60)
    records = list(ForwardMatches(a, s).with_controls(choice))
    assert len(records) == 2
    assert records[0]["control_case"] == 5 and "control_case" not in records[1]
    assert records[0]["other_case"] == 2 and records[1]["other_case"] == 4
    pairs = compare(a, s)
    opts = pd.DataFrame([guarded(row=0, **dict(zip(CONTEXT, [9, 2, 10, 3, 1])))])
    mark_supported(pairs, opts)
    assert pairs.available3.tolist() == [True, False]


def test_aggregate_control_report_no_control_and_both_directions():
    pairs = pd.DataFrame([dict(month="2026-11", part="test", method="context", case_no=1,
                               y=0, other_y=1)])
    assert summarize_forward(pairs)[0]["controlled"] == 0
    alt = pairs.assign(case_no=2, y=1, other_y=0, control_y=1)
    row = summarize_forward(pd.concat([pairs.assign(control_y=0), alt]))[0]
    assert row["c_gain"] == row["c_loss"] == row["gain"] == row["loss"] == 1


def test_report_escapes_embedded_json_and_separates_legacy_folders():
    html = render({"time": "</script><img src=x>"})
    assert "</script><img" not in html and "__DATA_JSON__" not in html
    assert "https://" not in html and "http://" not in html
    for folder in [".", "../escape", "nested/more"]:
        with pytest.raises(ValueError):
            run_folder(folder)


def test_report_requires_one_matching_candidate_and_true_observed_result():
    cases = pd.DataFrame([dict(case_no=1, df=.3, reason="candidate", value=54, chosen_value=60,
                               chosen_ratio=4., observed_at_original=1, gate70=60, proposed=60,
                               options=1, **{k: .16 for k in POST})])
    opts = pd.DataFrame([dict(case_no=1, guard="candidate", alt=4., proposed=60)])
    check_rows(cases, opts)
    with pytest.raises(ValueError):
        check_rows(cases.assign(post_df4=.17), opts)
    with pytest.raises(ValueError):
        check_rows(cases.assign(chosen_ratio=3.8), opts)
    with pytest.raises(ValueError):
        check_rows(cases.assign(reason="no_similar_history", proposed=58), opts)


def test_upper_step_diagnostic_partition_and_boundary():
    rows = pd.DataFrame([dict(case_no=i, month="2026-12", df=.30, part="test", value=54,
                              changed=False, **{k: peak for k in POST})
                         for i, peak in enumerate([.16, .23, .22, .21, .19])])
    opts = pd.DataFrame([dict(case_no=i, proposed=58, **dict(zip(CONTEXT, [5, 2, 6, 3, 1])))
                         for i in [3, 4]])
    details = explain_bounds(rows, opts)
    assert details.far75.tolist() == [False, True, False, False, False]
    assert details.missing.tolist() == [False, False, True, False, False]
    total = aggregate_bounds(rows, opts).iloc[0]
    assert total.n == 5 and total.failed == 4 and total.too_small == total.possible == 1
