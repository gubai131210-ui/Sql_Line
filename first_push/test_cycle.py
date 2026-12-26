"""本地合成轨迹，验证多次回放的时序边界和核算。"""
import re

import numpy as np
import pandas as pd
import pytest

from cycle_metrics import feedback_type, matched
from cycle_models import decide, two_step_reward
from cycle_replay import history_before
from cycle_rules import Bank, cell, current, gain_score
from cycle_samples import MAX_PUSH, Z, case_table, make_cycles, totals
from cycle_sim import ENGINES, Trial, paired_result, rotate, transform, update
from cycle_single import analyze, build_state, parse_request, retest, terminal
from samples import command
from source import measurement_query


def cycle(idx, values, start="2026-11-01", ratio=360, pos=1, gap=20, pause=None, reset=None):
    rows = []
    stamp = pd.Timestamp(start)+pd.Timedelta(minutes=5*idx)
    for k, value in enumerate(values):
        points = [100]*12
        points[(pos+5)%12] += value
        point = pos if value >= 0 else (pos+5)%12+1
        if k:
            stamp += pd.Timedelta(seconds=gap if pause != k else 150)
        counter = k if abs(value) <= 16 else k+1
        rows.append(dict(anon=idx, row_num=k+1, time=stamp, factory="38", cc=counter if reset!=k else 1,
                         mx=abs(value), pos=point, ratio=ratio, value=command(abs(value), ratio), torque=0,
                         **dict(zip([f"p{i+1}" for i in range(12)], points))))
    return rows


def build(*groups):
    return make_cycles(pd.DataFrame([r for group in groups for r in group]))[0]


def test_full_trace_is_readonly_and_default_preserved():
    text = measurement_query(full_trace=True)
    assert "WHERE a.row_num<=2" not in text and "WHERE a.row_num<=2" in measurement_query()
    assert not re.search(r"\b(INSERT|UPDATE|DELETE|INTO|MERGE|DROP|ALTER|EXEC)\b", text, re.I)


def test_pass_immediately_and_ignore_later_reentry():
    a = build(cycle(1, [30,16,30,19,15]), cycle(2, [30,17,16]), cycle(3, [30,18,17,-16]))
    assert a.groupby("case_no").size().tolist() == [1,2,3]
    cases = case_table(a)
    assert cases.passed_at.tolist() == [1,2,3] and not cases.failed_at_cap.any()
    assert totals(cases)["cum2"] == 2


def test_fifth_is_terminal_and_never_an_automatic_training_label():
    a = build(cycle(1, [30,18,18,18,18,17,0]), cycle(2, [30,28,24,20,17,16],pause=5))
    assert a.step.max() == MAX_PUSH == 5
    assert not a.loc[a.step==5, "clean"].any()
    result = totals(case_table(a))
    assert result["failed5"] == result["pass5"] == 1 and result["unknown"] == 0
    assert result["delayed"] == 1 and result["rapid_pass"] == 0


def test_disconnected_unknown_and_no_using_long_gap_feedback():
    a = build(cycle(1, [30,22,20,15],reset=2), cycle(2,[30,23,20,19,15],pause=2))
    cases = case_table(a)
    assert cases.unknown.tolist() == [True,False]
    assert not a[(a.case_no==2)&(a.step>=2)].clean.any()
    assert not a[(a.case_no==2)&(a.step>2)].before_ok.any()
    assert totals(cases)["unknown"] == 1


def test_current_features_only_look_backwards():
    x = build(cycle(1, [30,19,-20,16]))
    y = build(cycle(1, [30,19,16]))
    pd.testing.assert_frame_equal(current(x.iloc[:2]), current(y.iloc[:2]))
    assert x.direction.tolist() == ["first","same","opposite"]
    assert feedback_type(x)[-1] == "opposite" and x.prev_gain.iloc[1] == pytest.approx(11/54)
    assert x.prev_gain.iloc[2] == pytest.approx(39/34)
    assert not {"residual","value","ratio","y","gap","end","move0"}.intersection(current(x))
    assert len(history_before(x, x.end.iloc[1])) == 1


def test_repeated_vs_nonrepeated_training_state():
    a = build(cycle(1,[30,20,16]), cycle(2,[30,18,22,16]))
    reward, use = two_step_reward(a)
    assert use.all()
    np.testing.assert_allclose(reward,[.35,1,0,.35,1])
    assert not two_step_reward(a.iloc[:1])[1][0]


def training():
    return build(*(cycle(i, [30,30,30,30,30,30], start=f"2026-10-0{1+i%2}",
                         ratio=360 if i<12 else 400) for i in range(24)))


def test_same_group_and_operator_baseline_always_allowed():
    bank = Bank(training())
    s = current(build(cycle(1,[30,30,30,30,30,30])))
    opts, picks, scores = decide(bank, None, s, np.array([360]*5),
                                  ["original","one_step","median","larger","lookup"])
    assert opts.supported.all()
    assert opts.value[picks["one_step"]].tolist() == [54,60,60,60,60]
    assert opts.value[picks["larger"]].tolist() == [60]*5
    assert opts.value[picks["lookup"]].tolist() == [54]*5
    assert np.all(scores["median"]==0)
    assert cell(s)[2] == cell(s)[4] and cell(s)[0] != cell(s)[1]
    assert not bank.choices(s,np.array([365]*5)).supported.any()
    assert (gain_score(np.array([25]),np.array([0]),np.array([54])) == 0).all()


@pytest.mark.parametrize("idx",range(12))
def test_rotation_preserves_sign_and_selects_smaller_end(idx):
    z = np.array([[1.,2.,3.,4.,5.,6.]])
    z[0,idx%6] = 30 if idx<6 else -30
    other, p, offset = rotate(z, np.array([10]))
    assert other[0,0]==30 and offset[0]==idx and p[0]==(9+idx)%12+1
    np.testing.assert_allclose(np.sort(np.abs(other)),np.sort(np.abs(z)))


@pytest.mark.parametrize("engine", ENGINES)
def test_same_command_gives_same_post(engine):
    z = np.array([[30,20,10,0,-10,-20]])
    move = np.array([[-14,-7,-4,1,3,8]])
    result = transform(z,move,np.array([54]),np.array([54]),engine)
    np.testing.assert_array_equal(result,z+move)


def test_stop_limit_for_update():
    s = current(build(cycle(1,[30]*6))).tail(1)
    with pytest.raises(ValueError):
        update(s,np.array([[17.,0,0,0,0,0]]),np.array([360]),np.array([54]))


def test_simulation_reproduces_unchanged_path_then_never_calls_six():
    bank = Bank(training())
    raw = build(cycle(10,[30,16]),cycle(11,[30,30,16]),cycle(12,[30,30,30,30,30,16]))
    trial = Trial(raw, bank, None, 2)
    hit, stats = trial.run("original","anchor50")
    assert hit.tolist()==[1,1,2,2,0,0]
    assert stats["attempts"] == 16 and stats["borrowed"] == 2
    hit, stats = trial.run("original","resample")
    assert not hit.any() and stats["attempts"] == 30


def test_after_change_future_observed_result_never_used():
    bank = Bank(training())
    short = build(cycle(10,[30,30,16]))
    long = build(cycle(10,[30,30,30,30,30,30]))
    left = Trial(short, bank, None, 3).run("larger","anchor50")
    right = Trial(long, bank, None, 3).run("larger","anchor50")
    np.testing.assert_array_equal(left[1].pop("switch"),right[1].pop("switch"))
    assert left[1]["changed"] >= 3 and left[1] == right[1]
    np.testing.assert_array_equal(left[0],right[0])


def test_exact_pairing_ignores_outcomes_and_step_changes():
    a = build(cycle(10,[30,30,16]),cycle(11,[30,30,20,16],ratio=400))
    pairs = matched(a)
    assert pairs.shape == (2,2)
    np.testing.assert_array_equal(matched(a.assign(y=0)), pairs)
    assert a.step.iloc[pairs[0]].tolist() == a.step.iloc[pairs[1]].tolist()


def request(values):
    source = cycle(1, values)
    measurements = [dict(pos=row["pos"], points=[row[f"p{k}"]/100 for k in range(1,13)],
                         time=str(row["time"]), ratio=row["ratio"]/100) for row in source]
    return dict(factory="38", measurements=measurements)


@pytest.mark.parametrize("values,reason", [
    ([16],"passed"), ([30,16],"passed"), ([30,21,18,18,17,16],"passed"),
    ([30,21,18,19,18,17],"failed_after_five")])
def test_terminal_does_not_request_another_ratio(values,reason):
    payload = request(values)
    for k in ["ratio","pos"]:
        del payload["measurements"][-1][k]
    result = analyze(parse_request(payload), None)
    assert result["stop"] and result["reason"] == reason
    assert result["completed_pushes"] == len(values)-1 and result["chosen_ratio"] is None


def test_no_sixth_or_continuing_passed_measurement():
    for values in [[30,16,17], [25]*7]:
        with pytest.raises(ValueError):
            parse_request(request(values))
    payload = request([30,25])
    payload["measurements"][1]["time"] = payload["measurements"][0]["time"]
    with pytest.raises(ValueError):
        parse_request(payload)


def test_retest_state_matches_full_trace_and_no_label_dependency():
    values = [30,-23,-22,18,17]
    batch = build(cycle(1, values+[0]))
    for k in range(2,6):
        rows = parse_request(request(values[:k]))
        assert terminal(rows) is None
        observed = build_state(rows)
        pd.testing.assert_frame_equal(observed,current(batch.iloc[[k-1]])[observed.columns],check_dtype=False)
    out = retest(rows,Bank(training()))
    assert out["late_proxy"] and out["chosen_value"] == command(17,360)


def test_retest_rule_never_increases_after_reversal():
    bank=Bank(training())
    a = current(build(cycle(1,[30,-30,-16])))
    keys=cell(a)
    bank.alts[keys[1], :2] = [360,400]
    bank.median[keys[1],0] = .3
    opts, pick, scores=decide(bank,None,a,np.array([360,360]),["retest","six_median","intervals"])
    assert opts.value[pick["six_median"][1]]==60
    assert opts.value[pick["retest"][1]]==54
    assert np.isfinite(scores["intervals"]).all()


def test_paired_control_cuts_history_after_policy_first_divergence():
    bank = Bank(training())
    raw = build(cycle(1,[30,30,16]))
    trial = Trial(raw,bank,None,3)
    orig, original_stats = trial.run("original","anchor50")
    hit, stats = trial.run("larger","anchor50")
    daily = []
    record=paired_result(trial,"larger","anchor50",hit,stats,orig,original_stats,daily)
    assert orig.tolist() == [2,2,2] and stats["switch"].tolist() == [1,1,1]
    assert record["base2"] == 0 and record["base5"] == 0 and record["delta5"] == 0
    assert len(daily) == 1 and daily[0]["products"] == 1


def test_front_threshold_requires_similar_levels_and_rolls_to_one_step():
    bank = Bank(training())
    s=current(build(cycle(1,[30,30,16])))
    key=cell(s)[0]
    bank.median[key,0]=bank.last[key,0]=.25
    opts,picks,_=decide(bank,None,s,np.array([360,360]),["cross","dual"])
    assert opts.value[picks["cross"]].tolist()==[60,60]
    s["average"]+=4
    opts,picks,_=decide(bank,None,s,np.array([360,360]),["cross","dual"])
    assert opts.value[picks["dual"]].tolist()==[54,60]
