"""定向回放、不同厂别覆盖与单颗解释的一致性检查。"""
import numpy as np
import pandas as pd

from cycle_ablation import conditional_outcomes, selected_trial, subsets
from cycle_close import projection_detail
from cycle_explain import explain_options
from cycle_rules import Bank, cell
from cycle_sim import supported_factories, Trial
from cycle_single import build_state, parse_request, retest
from cycle_window import score_window
from test_cycle import build, cycle, request, training
from test_cycle_window import context


def test_explanations_match_both_identical_share_and_aimed_cases():
    a=context()
    main=pd.DataFrame(dict(live_options=[1],close20_ratio=[4.],decay_ratio=[4.]),index=[len(a)-1])
    item=list(explain_options(a,main))[0]
    assert item["chosen"] and item["reason"]=="eligible"
    assert item["close20_n"]==20 and item["base_peak"]==.165 and item["alt_peak"]==.15
    assert item["base_share"]==0 and item["alt_share"]==1
    z=np.array([35,0,0,0,0,0])
    gains=np.tile([.25,0,0,0,0,0],(20,1))
    tied=projection_detail(score_window(z,gains,np.array([54,60]),10))
    assert tied["reason"]=="eligible" and tied["base_share"]==tied["alt_share"]==0


def test_calendar_sample_partition_is_complete():
    chosen=pd.DataFrame(dict(base_share=[0,.1,0],alt_share=[0,.1,.2],alt_peak=[.17,.14,.16]))
    sections=subsets(chosen)
    assert sections["all"].sum()==3 and sections["zero"].sum()==1
    assert sections["over"].sum()==1
    assert np.all(sections["unchanged"]^sections["increased"])


def test_ablation_identical_random_rows_after_subset_selection():
    bank=Bank(training())
    raw=build(cycle(1,[30,30,16]),cycle(2,[30,30,16]),cycle(3,[30,30,16]))
    full=Trial(raw,bank,None,2)
    flags=pd.DataFrame(dict(alt=[4.]),index=[2])
    chosen=selected_trial(raw,bank,flags,2)
    assert chosen.first.case_no.tolist()==[2]
    np.testing.assert_array_equal(full.random[2:4],chosen.random)
    assert selected_trial(raw,bank,flags.iloc[:0],2) is None


def test_no_gain_from_late_pass_when_it_costs_more_attempts():
    a=np.array([1,2,5,0,0,0])
    b=np.array([2,1,0,5,1,1])
    row=conditional_outcomes(a,b,[True,True,False],2)
    assert row["net5"]==row["net1"]==row["saved_pushes"]==0
    assert row["gained1"]==row["lost1"]==.5


def test_unsupported_factory_is_not_added_in_refinements():
    primary=training()
    rare=primary[primary.case_no==1].copy()
    rare["factory"]="46"
    bank=Bank(pd.concat([primary,rare],ignore_index=True))
    use=supported_factories(pd.concat([primary,rare],ignore_index=True),bank)
    assert use.factory.unique().tolist()==["38"] and len(use)==len(primary)


def test_single_reports_the_actual_knn_source_and_reversal():
    bank=Bank(training())
    rows=parse_request(request([30,30]))
    result=retest(rows, bank, "guard_knn")
    obs=result["comparisons"]
    assert not result["forced_down"] and obs[0]["knn_gain"]==0
    assert all("knn_score" in item and "knn_gain" in item for item in obs)
    assert all(item["knn_gain"]==item["knn_score"]-obs[0]["knn_score"] for item in obs)
    opposite=parse_request(request([30,-30]))
    opposite[-1].update(ratio=400,value=60)
    result=retest(opposite,bank,"guard_knn")
    # 该厂该对端没有同组历史，不能强行选择一个更小档位。
    assert not result["forced_down"] and result["chosen_value"]==60
    bank.alts[cell(build_state(opposite))[0], :2] = [360,400]
    lower=retest(opposite,bank,"guard_knn")
    assert lower["forced_down"] and lower["chosen_value"]==54
