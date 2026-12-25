"""全部测试使用合成数据，禁止连接设备、数据库或加载真实配置。"""
import re

import numpy as np
import pandas as pd
import pytest

from evaluate import windows, output_dir
from features import features, history_features, with_action
from models import delayed_offsets
from policy import consensus, matched_pairs, pair_metrics, supported_options
from response import ResponseKNN
from samples import MOVES, build_samples, command
from source import POINTS, measurement_query, odbc_string, parse_config


def sample(k, before=30, after=16, other=0, pos=1, gap=20):
    rows = []
    for j, delta in enumerate([before, after]):
        p = [100] * 12
        p[(pos+5) % 12] += delta
        p[(pos+6) % 12] += other if j else 0
        rows.append(dict(anon=k, row_num=j+1, factory="38", cc=1,
                         time=pd.Timestamp("2026-11-15") + pd.Timedelta(seconds=k*60+j*gap),
                         mx=abs(delta), pos=pos if j == 0 else 11, torque=2555, ratio=360,
                         value=command(before, 360), **dict(zip(POINTS, p))))
    return rows


def make(*groups):
    return build_samples(pd.DataFrame([r for g in groups for r in g]))[0]


@pytest.mark.parametrize("pos", range(1, 13))
def test_each_position_and_same_counter(pos):
    a = make(sample(1, pos=pos))
    assert (a.loc[0, ["residual", "y"]].to_list()) == [16, 1]
    assert features(a)[0].loc[0, "rel6"] == 130


def test_threshold_and_whole_product():
    a = make(sample(1, before=16), sample(2, before=17), sample(3, after=17),
             sample(4, after=-17), sample(5, after=-16), sample(6, after=0, other=17))
    assert a.outcome.tolist() == ["pass", "same_side", "reverse_side", "pass", "other_diameter"]


def test_invalid_pairs_and_duplicate_id():
    wrong = sample(1)
    wrong[0]["pos"] = 7
    missing = sample(2)
    missing[1]["p5"] = None
    mismatch = sample(3)
    mismatch[0]["value"] = 0
    assert make(wrong, missing, mismatch, sample(5, gap=121), sample(6)[:1]).empty
    with pytest.raises(ValueError):
        make(sample(1), sample(1))


def test_counter_and_output_boundaries():
    groups = [sample(i) for i in range(4)]
    for i, group in enumerate(groups):
        group[1]["cc"] = i
    assert make(*groups).post_counter.tolist() == [1, 2]
    assert output_dir("batch").parent.name == "local"
    with pytest.raises(ValueError):
        output_dir("../../Sql_Line")


def test_integer_conversion_and_candidate():
    assert [command(30, 360), command(26, 365), command(19, 900)] == [54, 47, 85]
    x, _ = features(make(sample(1)))
    assert with_action(x, 400).value.iloc[0] == 60
    assert x.value.iloc[0] == 54
    assert not set(x) & {"torque", "post", "residual", "anon", "time", "gap", "y", "outcome"}
    assert not set(x) & set(MOVES)


@pytest.mark.parametrize("pos", range(1, 13))
def test_response_model_uses_all_diameters(pos):
    a = make(sample(1, pos=pos, after=-16))
    x, _ = features(a)
    assert a.move0.iloc[0] == -46
    m = ResponseKNN().fit(x, a[MOVES])
    assert m.predict_proba(x)[0, 1] == 1
    assert m.predict_proba(with_action(x, 420))[0, 1] == 0
    a.loc[0, "move3"] = 17
    assert ResponseKNN().fit(x, a[MOVES]).predict_proba(x)[0, 1] == 0


def test_delayed_observations_and_no_leakage():
    a = make(sample(1, gap=120), sample(2), sample(3), sample(4), sample(5, pos=5))
    f = history_features(a)
    assert f.n15.tolist() == [0, 0, 1, 3, 0]
    other = a.copy()
    other.loc[0, ["y", "residual"]] = [0, -20]
    pd.testing.assert_frame_equal(features(a)[0].iloc[:3], features(other)[0].iloc[:3])
    assert features(a)[0].loc[3, "ewma"] != features(other)[0].loc[3, "ewma"]
    pred = pd.Series(0.5, index=a.index)
    offsets = delayed_offsets(a, pred)
    assert offsets.iloc[:3].tolist() == [0, 0, 0.075]
    assert not np.isclose(offsets.iloc[3], delayed_offsets(other, pred).iloc[3])


def test_history_expires_and_is_partitioned():
    a = make(sample(1), sample(2), sample(70))
    a.loc[1, "factory"] = "46"
    h = history_features(a)
    assert h.nhour.tolist() == [0, 0, 0]
    assert h.n15.tolist() == [0, 0, 1]


def test_splits_purge_crossing_boundaries():
    starts = pd.to_datetime(["2026-10-31 23:59:55", "2026-11-01 00:00:00",
                             "2026-11-08 00:00:00", "2026-11-15 00:00:00"])
    s = windows(pd.DataFrame({"time": starts, "end": starts + pd.Timedelta(seconds=20)}),
                "2026-11")
    assert sum(m.astype(int) for m in s.values()).tolist() == [0, 1, 1, 1]
    assert s["cal"].iloc[1] and s["valid"].iloc[2] and s["test"].iloc[3]


def test_no_reuse_in_pairing_and_tie_score():
    a = make(sample(1), sample(2, after=30), sample(3), sample(4, pos=2))
    a.loc[1, ["value", "ratio"]] = [60, 400]
    p = matched_pairs(a)
    assert p.tolist() == [[0, 1]]
    dummy = type("Flat", (), {"predict": lambda self, x: np.full(len(x), 0.5)})()
    metrics = pair_metrics(dummy, features(a)[0], a, p)
    assert metrics["near_score"] == metrics["rank_score"] == 0.5


def test_support_before_start_and_one_vote_per_model_family():
    a = make(*(sample(i) for i in range(21)))
    start = pd.Timestamp("2026-11-15")
    a.loc[:19, "time"] -= pd.to_timedelta(np.tile([1, 2], 10), unit="D")
    a["end"] = a.time + pd.Timedelta(seconds=30)
    a.loc[10:19, ["value", "ratio"]] = [60, 400]
    eligible = a.time >= start
    options = supported_options(a, start, eligible)
    assert options.row.tolist() == [20]
    a.loc[19, "end"] = start
    assert supported_options(a, start, eligible).empty
    scores = pd.DataFrame({"LightGBM": [0.1], "LightGBM_R2R": [0.1],
                           "b": [0.1], "c": [0.1], "d": [-0.1], "e": [-0.1]})
    info, _ = consensus(options, scores, "LightGBM", a, pd.Series({20: 0.3}))
    assert info["flagged"] == 0
    scores["d"] = 0.01
    info, cases = consensus(options, scores, "LightGBM", a, pd.Series({20: 0.3}))
    assert info["higher"] == 1 and cases.pred_untried.iloc[0] == pytest.approx(0.4)


def test_driver_and_query(tmp_path):
    cfg = tmp_path / "测试.config"
    cfg.write_text("""<configuration><connectionStrings><add name="MeasureDB"
        connectionString="Server=local;Database=test;User Id=dummy;Pwd='a;b}c'"/>
        </connectionStrings></configuration>""", encoding="utf-8")
    dsn = odbc_string(parse_config(cfg), "ODBC Driver 18 for SQL Server")
    assert "PWD={a;b}}c}" in dsn and "ApplicationIntent=ReadOnly" in dsn
    assert not re.search(r"\b(INSERT|DELETE|UPDATE|MERGE|INTO|DROP|ALTER|EXEC)\b",
                         measurement_query(), re.IGNORECASE)
