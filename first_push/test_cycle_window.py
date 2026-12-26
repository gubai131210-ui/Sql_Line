"""逐颗更新的时间边界、候选、组合策略和模拟账目。无数据库或设备依赖。"""
import numpy as np
import pandas as pd
import pytest

from cycle_models import decide
from cycle_replay import cutoff
from cycle_report import check_simulation, scenario_rows
from cycle_rules import Bank, current
from cycle_samples import case_table, time_part
from cycle_sim import simulate
from cycle_single import NeighborOnly, analyze, parse_request, retest, window_first
from cycle_window import (FIRST_FIELDS, LIVE, WindowHistory, add_windows, choose_windows,
                          estimated_first, score_window)
from test_cycle import build, cycle, request, training


@pytest.mark.parametrize("date", ["2026-10-07", "2026-10-14", "2026-10-31", "2026-12-31"])
def test_first_retest_at_cutoff_is_not_in_previous_part(date):
    begin = pd.Series(pd.to_datetime([date+" 23:59:40", date+" 23:59:39"]))
    parts = time_part(begin, begin+pd.Timedelta(seconds=20))
    assert parts.iloc[0]=="boundary" and parts.iloc[1]!="boundary"
    cases = case_table(build(cycle(0,[30,30,16],start=str(begin[1]))))
    assert cases.part.iloc[0]==parts.iloc[1] and cases.passed_at.iloc[0]==2


def test_delayed_feedback_keeps_current_action_without_reset():
    payload = request([30,25,23])
    payload["measurements"][-1]["time"] = "2026-11-02 00:00:00"
    r = analyze(parse_request(payload), None)
    assert r["reason"]=="outside_continuous_history" and not r["stop"]
    assert r["next_step"]==3 and r["chosen_ratio"]==3.6
    end = request([30,20,19,18,17,18])
    end["measurements"][-1]["time"] = "2026-11-02 00:00:00"
    r = analyze(parse_request(end), None)
    assert r["reason"]=="failed_after_five" and r["stop"] and r["next_step"] is None


def context():
    rows = [cycle(i, [30,17], start=f"2026-10-0{1+i%2}", ratio=360 if i<12 else 400)
            for i in range(24)]
    # 每单位正好回落 0.25，估计原档残差 16.5，升档后 15。
    cases = build(*rows, cycle(24,[30,16], start="2026-10-09"))
    cases["move0"] = -.25*cases.value
    return cases[cases.step==1].reset_index(drop=True)


def test_window_counts_only_completed_history_before_decision():
    first = context()[FIRST_FIELDS].copy()
    i = len(first)-1
    now = first.time.iloc[i]
    first.loc[0,"end"] = now
    first.loc[1,"end"] = now-pd.Timedelta(seconds=1)
    first.loc[2,"end"] = now+pd.Timedelta(seconds=1)
    first.loc[3,"clean"] = False
    first.loc[4,"average"] += 3.1
    ids = WindowHistory(first).completed(i)
    assert 1 in ids and set(ids).isdisjoint({0,2,3,4,i})


def test_window_rule_and_all_its_single_measurement_picks():
    steps = context()
    add_windows(steps)
    last = steps.iloc[-1]
    assert last.live_options == 1
    assert last.hour_n==0 and last.hour_ratio==360
    assert last.live20_n==20 and last.live50_n==24
    rows = parse_request(request([30]))
    rows[0]["time"] = last.time
    for key in LIVE:
        out = window_first(rows[0],steps,key)
        assert out["chosen_ratio"] == last[key+"_ratio"]/100
        assert out["chosen_value"] == (54 if key=="hour" else 60)


def test_no_future_or_post_measurement_leak_in_window_selection():
    first = context()[FIRST_FIELDS].copy()
    mask = first.index==len(first)-1
    before = estimated_first(first,mask)
    first.loc[mask,["move0", "clean"]] = [-16.,False]
    later = pd.concat([first, first.tail(1)]*2,ignore_index=True)
    later.loc[len(first):,"end"] += pd.Timedelta(days=60)
    after = estimated_first(later,later.index==len(first)-1)
    pd.testing.assert_frame_equal(before,after)


def test_unknown_window_support_reversal_floor_and_multi_axis():
    z = np.array([30,0,0,0,0,0])
    v = np.array([54,60])
    gains = np.zeros((20,6))
    gains[:,0] = .25
    assert score_window(z,gains,v,21)["index"]==0
    assert score_window(z,gains,v,10)["cautious"]==1
    gains[:2,0] = .8
    assert score_window(z,gains,v,10)["index"]==0
    gains[:,0] = .25
    gains[:,1] = -.3
    assert score_window(z,gains,v,10)["index"]==0
    gains[:,0],gains[:,1] = .4,0.
    assert score_window(z,gains,v,10)["index"]==0


def test_windows_need_exact_agreement():
    mock = {k: dict(index=2, cautious=1) for k in ["hour","live20","live50"]}
    assert choose_windows(mock)["together"] == 2
    mock["live20"]["index"] = 1
    assert choose_windows(mock)["together"] == 0


def test_nearest_vote_single_and_batch_use_same_model_inputs():
    rows = parse_request(request([30,30]))
    s = current(build(cycle(1,[30,30,16]))).iloc[[1]].reset_index(drop=True)
    bank = Bank(training())
    opts, picked, _ = decide(bank, NeighborOnly(bank), s, np.array([360]), ["knn","agree_again"])
    for key in ["knn","agree_again"]:
        assert retest(rows, bank, key)["chosen_value"] == opts.value[picked[key][0]]


def test_same_upper_bound_for_all_windows_and_simulation_accounting():
    bank = Bank(training())
    raw = build(cycle(1,[30,30,16]),cycle(2,[30,16]))
    for key in LIVE:
        raw[key+"_ratio"] = np.where(raw.step==1,400,np.nan)
    daily = []
    sim = pd.DataFrame(simulate(raw,bank,NeighborOnly(bank),3,methods=["original"],
                                engines=["anchor50"],daily=daily))
    sim["month"]="2026-11"
    check_simulation(sim)
    rows = list(scenario_rows(sim,pd.DataFrame(daily)))
    assert len(rows)==len(sim) and set(LIVE)<=set(sim.method)
    assert (sim.attempts<=sim.n*5).all()
    bad = sim.copy()
    bad.loc[0,"attempts"]+=1
    with pytest.raises(ValueError):
        check_simulation(bad)
    bad = sim.copy()
    bad.loc[0,"loss5"]+=1
    with pytest.raises(ValueError):
        check_simulation(bad)
    with pytest.raises(ValueError):
        check_simulation(pd.concat([sim,sim]))


def test_sane_time_grid():
    assert cutoff("2026-12","test")==pd.Timestamp("2026-12-15")
