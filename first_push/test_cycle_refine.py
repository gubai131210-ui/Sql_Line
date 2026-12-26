"""指令外推、恶化时保留原档、复推使用近邻的边界。"""
import numpy as np
import pandas as pd
import pytest

from cycle_close import NEAR, close_actions, close_pool, decay_score, fraction_far
from cycle_models import REFINED, decide, guard_knn
from cycle_rules import Bank, Choices, current, one_step_rule
from cycle_sim import Trial
from cycle_single import NeighborOnly, parse_request, retest, window_first
from cycle_window import FIRST_FIELDS
from test_cycle import build, cycle, request, training
from test_cycle_window import context


def test_historical_dose_bound_applies_to_both_commands():
    doses=np.array([10,90,100,101,120,125])
    assert close_pool(100,115,doses).tolist()==[False,False,True,True,False,False]
    assert fraction_far(doses,115)==pytest.approx(2/6)
    assert np.isnan(fraction_far([],100))


def test_priority_keeps_only_real_marginal_improvement():
    z=np.array([30.,0,0,0,0,0])
    move=np.zeros((20,6))
    move[:,0]=.25
    values=np.array([54,60])
    age=np.arange(20)*.1
    score,effective=decay_score(z,move,age,values)
    assert score==pytest.approx(1) and 19<effective<=20
    assert decay_score(z,move[:3],age[:3],values)[0]==0
    move[:3,0]=.8
    assert decay_score(z,move,age,values)[0]==0


def test_close_window_single_and_batch_match():
    steps=context()
    a=steps[FIRST_FIELDS].copy()
    rows=parse_request(request([30]))
    rows[0]["time"]=a.time.iloc[-1]
    out=close_actions(a,a.index==len(a)-1,np.full(len(a),60))
    assert out.close20_n.iloc[0]==20 and out.live20_far.iloc[0]==0
    for name in NEAR:
        r=window_first(rows[0],steps,name)
        assert r["chosen_ratio"]==out[name+"_ratio"].iloc[0]/100
        assert r["chosen_value"]==60


def probe():
    s=pd.DataFrame(dict(step=[1,2,3,4,5,4,3],direction=["first","same","same","same","same","opposite","other"],
                        drop=[0,0,3,-1,4,4,4]))
    n=len(s)
    opts=Choices(np.arange(n).repeat(3),np.tile([360,340,380],n),np.tile([54,51,57],n),
                 np.arange(n)*3,np.ones(n,bool))
    return s,opts


@pytest.mark.parametrize("mode,expected",[
    ("one_step",[54,57,57,57,54,51,54]), ("steady",[54,57,57,54,54,51,54]),
    ("flip_only",[54,54,54,54,54,51,54])])
def test_conservative_increase_modes(mode,expected):
    s,opts=probe()
    assert opts.value[one_step_rule(s,opts,mode)].tolist()==expected


def test_guarded_nearest_never_increases_on_opposite_or_worsening():
    s,opts=probe()
    scores=dict(knn=np.tile([.5,.4,.6],len(s)))
    picked=guard_knn(s,opts,scores)
    assert opts.value[picked].tolist()==[54,57,57,54,57,51,57]
    scores["knn"]-=np.tile([0,0,.09],len(s))
    assert opts.value[guard_knn(s,opts,scores)].tolist()==[54,54,54,54,54,51,54]


def test_each_extra_policy_can_be_replayed_and_keeps_five_limit():
    raw=build(cycle(1,[30,30,30,30,30,17]))
    for field,_ in REFINED.values():
        if field:
            raw[field]=np.where(raw.step==1,400,np.nan)
    bank=Bank(training())
    test=Trial(raw,bank,NeighborOnly(bank),2)
    for key in REFINED:
        hit,stats=test.run(key,"anchor50")
        assert hit.max()<=5 and stats["attempts"]<=10


def test_single_guard_regenerates_exact_same_knn():
    rows=parse_request(request([30,30]))
    s=current(build(cycle(1,[30,30,16]))).iloc[[1]].reset_index(drop=True)
    bank=Bank(training())
    for method in ["steady","flip_only","guard_knn"]:
        opt,picks,_=decide(bank,NeighborOnly(bank),s,np.array([360]),[method])
        assert retest(rows,bank,method)["chosen_value"]==opt.value[picks[method][0]]
