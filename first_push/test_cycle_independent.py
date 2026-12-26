"""复推的额外实绩及响应检验不读取后件状态作为当前模型的输入。"""
import numpy as np
import pandas as pd
import pytest

from cycle_independent import METHODS, independent_checks, matched_checks, recorded_actions
from test_cycle import build, cycle


def observations():
    a=build(cycle(0,[30,30,30,16],start="2026-11-16"),
            cycle(1,[30,30,16],start="2026-11-16",ratio=400))
    cols=["case_no","step","part","value","y"]
    primary=a[cols].copy()
    extra=primary.copy()
    for name in METHODS:
        target=extra if name in {"guard_knn","steady","flip_only"} else primary
        target[name]=a.value
    extra.loc[(extra.case_no==1)&(extra.step>1),"guard_knn"]=60
    return a,primary,extra


def test_only_earliest_change_is_counted_once():
    out=recorded_actions(*observations())
    result=pd.DataFrame(independent_checks(out))
    g=result[result.method=="guard_knn"]
    assert (g[g.group=="first_change"].changed==1).all()
    assert (g[g.group=="all"].changed==2).all()
    assert set(out.step)=={2,3}
    assert (result[result.method=="original"].net==0).all()
    assert result["mode"].nunique()==11


def test_later_match_verifies_observed_commands_and_outcomes():
    out=recorded_actions(*observations())
    pairs=pd.DataFrame([dict(case_no=1,other=2,step=2,v0=54,v1=60,y0=0,y1=1,day="2026-11-16",
                             part="test",rms=2.)])
    matches=pd.DataFrame(matched_checks(out,pairs))
    assert (matches[matches.method=="guard_knn"].only_new==1).all()
    assert matches[~matches.method.eq("guard_knn")].matched.sum()==0
    with pytest.raises(ValueError):
        list(matched_checks(out,pairs.assign(v1=50)))


def test_no_late_or_impossible_alternative():
    a,primary,extra=observations()
    with pytest.raises(ValueError):
        recorded_actions(a,primary.iloc[1:],extra)
    out=recorded_actions(a,primary,extra)
    with pytest.raises(ValueError):
        list(independent_checks(out.assign(guard_knn=np.full(len(out),99))))
