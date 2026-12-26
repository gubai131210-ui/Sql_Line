"""分档边界与额外压力测试的合成验证。"""
import numpy as np
import pandas as pd
import pytest

from cycle_evidence import add_follow, boundary_pairs, boundary_stats
from cycle_report import band_rows, day_limits
from cycle_stress import perturb, pressure_metrics, window_score
from cycle_window import FIRST_FIELDS, WindowHistory
from dose_features import DIMS
from test_cycle_window import context


def example():
    a = pd.DataFrame(dict(day=["2026-11-02"]*5, month=["2026-11"]*5, factory=["38"]*4+["46"],
                         pos=[1]*5, df=[25,25,26,26,26], value=[80,80,46,46,46],
                         time=pd.date_range("2026-11-02", periods=5, freq="30s"),
                         actual_outcome=["pass","pass","reverse_side","pass","pass"]))
    x = pd.DataFrame(np.zeros((5,6)),columns=DIMS)
    x["df"] = a.df
    x["average"] = [39,39,39,39,39]
    return a,x


def test_boundary_matched_without_replacement_or_labels():
    a,x = example()
    pairs = pd.DataFrame(boundary_pairs(a,x,25))
    assert len(pairs)==2 and pairs.case0.nunique()==pairs.case1.nunique()==2
    assert set(pairs.case1)=={3,4}
    raw = pd.DataFrame(boundary_pairs(a.assign(actual_outcome="same_side"),x,25))
    np.testing.assert_array_equal(pairs[["case0","case1"]],raw[["case0","case1"]])
    rows = list(boundary_stats(pairs))
    assert rows[0]["reverse_side1"]==1 and rows[1]["n"]==2
    x.loc[3,"average"]=43
    assert len(list(boundary_pairs(a,x,25)))==1


def test_action_match_control_is_optional():
    summary = pd.DataFrame([dict(part="test",month="2026-12",method="live20")])
    items = pd.DataFrame([dict(part="test",month="2026-12",method="live20",y=0,other_y=1)])
    add_follow(summary,items)
    assert summary.triples.iloc[0]==summary.only_new3.iloc[0]==0
    assert summary.only_new.iloc[0]==1
    add_follow(summary,items.assign(control_y=0))
    assert summary.triples.iloc[0]==summary.only_new3.iloc[0]==1


def test_grouped_scenarios_respect_lost_and_gained():
    daily = dict(day=["2026-11-10","2026-11-11"],method="live20", engine="scaled",lower=26,products=12)
    for k in [1,3,5]:
        daily.update({f"d{k}":[1,-1],f"lost{k}":[0,1],f"gained{k}":[1,0]})
    frame=pd.DataFrame(daily)
    row=list(band_rows(frame))[0]
    assert row["diff1"]==row["diff5"]==0 and row["products"]==24
    with pytest.raises(ValueError):
        list(band_rows(frame.assign(lost1=0)))
    assert np.isnan(day_limits(frame.iloc[:1],["d1"])).all()


def test_no_effect_has_zero_gain_in_every_assumption():
    post=np.zeros((2,6))
    post[:,0]=[16,-17]
    models=list(perturb(post,post,np.array([12,15]),np.zeros(2)))
    assert len(models)==11
    for _, pred in models:
        assert not any(pressure_metrics(pred,post).values())


def test_unit_sensitivity_keeps_each_directed_component():
    post=np.array([[17.,0.,0.,0.,0.,0.],[16.,0.,0.,0.,0.,0.]])
    move=np.array([[-16.,0.,0.,0.,0.,0.],[0.,0.,0.,0.,0.,10.]])
    after=dict(perturb(post,move,np.array([40,40]),np.array([5,5])))
    np.testing.assert_allclose(after["proportional"][:,0],[15,16])
    np.testing.assert_allclose(after["damped"][:,0],[16,16])
    assert pressure_metrics(after["proportional"],post)["gained"]==1


def test_forecast_on_current_command_uses_completed_history():
    steps=context()[FIRST_FIELDS]
    h=WindowHistory(steps)
    pred=window_score(h,len(steps)-1,54)
    assert pred["common"] and not pred["with_hour"]
    assert pred["live20"]==0 and np.isnan(pred["hour"])
    assert window_score(h,len(steps)-1,60)["live20"]==1
