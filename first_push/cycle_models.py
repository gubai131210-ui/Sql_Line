"""单步和两步目标并排检验。回放前冻结模型，输入只有当前测量、已结束的上次推动及候选指令。"""
import numpy as np
import pandas as pd
from catboost import CatBoostClassifier
from lightgbm import LGBMRegressor
from scipy.spatial import cKDTree
from sklearn.linear_model import LogisticRegression
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import StandardScaler
from sklearn.tree import DecisionTreeClassifier

from cycle_rules import SIMPLE, current, front_rule, on_retest, one_step_rule, simple_scores
from cycle_samples import Z
from cycle_window import LIVE
from models import SEED, THREADS, tree
from samples import LIMIT

CLASSIFY = ["logit", "cart", "knn", "gb_static", "gb_feedback", "cat"]
ALL = [*SIMPLE, *CLASSIFY, "two_step", "combined"]
POLICIES = ["original", "next_up", "one_step", "retest", "cross", "dual", *ALL, "restrained", "agree_again"]
# 组合策略指定首推来源及后续规则。首推列缺失时整条策略都不纳入对比。
COMBINATIONS = {
    **{k: (k+"_ratio", "one_step") for k in LIVE},
    "live20_vote": ("live20_ratio", "agree_again"), "live20_knn": ("live20_ratio", "knn"),
    "sequence": ("strict_ratio", "retest"), "priority": ("priority_ratio", "retest"),
    "strict_ladder": ("strict_ratio", "one_step"), "triple_ladder": ("priority_ratio", "one_step"),
    "recent_ladder": ("recent_ratio", "one_step"), "benefit_ladder": ("benefit_ratio", "one_step"),
    "recent_vote": ("recent_ratio", "agree_again"), "benefit_vote": ("benefit_ratio", "agree_again"),
}


REFINED = {
    "steady": (None,"steady"), "flip_only": (None,"flip_only"),
    "guard_knn": (None,"guard_knn"), "live20_steady": ("live20_ratio","steady"),
    "live20_guard": ("live20_ratio","guard_knn"), "close20_steady": ("close20_ratio","steady"),
    "close20_guard": ("close20_ratio","guard_knn"), "close20_knn": ("close20_ratio","knn"),
    "recent_guard": ("recent_ratio","guard_knn"), "benefit_guard": ("benefit_ratio","guard_knn"),
    "live50_guard": ("live50_ratio","guard_knn"), "cautious_guard": ("cautious20_ratio","guard_knn"),
    "decay_guard": ("decay_ratio","guard_knn"), "decay_steady": ("decay_ratio","steady"),
    "decay_knn": ("decay_ratio","knn"), "recent_knn": ("recent_ratio","knn"),
    "benefit_knn": ("benefit_ratio","knn"), "live50_knn": ("live50_ratio","knn"),
}


def design(s, row, v, prior=True):
    z = s[Z].to_numpy(float)[row]
    angle = (s.pos.to_numpy()[row]-1)*np.pi/6
    df = s.df.to_numpy()[row]
    stage = np.minimum(4, s.step.to_numpy()[row])
    effective = 2*v/df
    cols = [stage, s.factory.eq("46").to_numpy(int)[row], np.cos(angle), np.sin(angle),
            *z.T, s.average.to_numpy()[row], (np.abs(z)>LIMIT).sum(axis=1),
            np.sort(np.abs(z), axis=1)[:, -2], v, effective, effective**2, v/np.maximum(1, df-16)]
    if prior:
        old = s.prev_gain.to_numpy()[row].clip(-1, 1.5)
        same = s.direction.eq("same").to_numpy()[row]
        opposite = s.direction.eq("opposite").to_numpy()[row]
        cols.extend([same, opposite, old, same*old*v, opposite*v, same*v])
        cols.extend(s[k].to_numpy()[row] for k in ["initial", "prev_df", "prev_value",
                                                   "prev_residual", "drop", "prev_movement"])
    return np.column_stack(cols)


def location(s, row, v):
    z = s[Z].to_numpy(float)[row]
    radians = (s.pos.to_numpy()[row]-1)*np.pi/6
    return np.column_stack([z/6, np.cos(radians)*3, np.sin(radians)*3,
                            s.factory.eq("46").to_numpy()[row]*5,
                            s.average.to_numpy()[row]/4, v/12, s.prev_gain.to_numpy()[row]*2,
                            s.direction.eq("opposite").to_numpy()[row]*4,
                            s.direction.eq("same").to_numpy()[row]*2,
                            np.minimum(3, s.step.to_numpy()[row])*4])


class Nearest:
    def __init__(self, s, v, y):
        self.tree = cKDTree(location(s, np.arange(len(s)), v))
        self.k, self.y = min(len(s), 48), y

    def predict(self, s, row, v):
        dist, ix = self.tree.query(location(s, row, v), k=list(range(1, self.k+1)), workers=2)
        w = 1/(.25+dist**2)
        return np.sum(w*self.y[ix], axis=1)/w.sum(axis=1)


def two_step_reward(t):
    # 第二步结果只能来自训练截止前同一颗的连续、无停顿推次，不能把缺测当失败。
    lookup = t.set_index(["case_no", "step"]).y
    nxt = pd.MultiIndex.from_arrays([t.case_no, t.step+1])
    follow = lookup.reindex(nxt).to_numpy()
    now = t.y.to_numpy(float)
    use = (now == 1) | np.isfinite(follow) | (t.step.to_numpy() == 4)
    reverse = t.residual.to_numpy() < -LIMIT
    value = now + .35*(1-now)*np.nan_to_num(follow) - .15*reverse
    return value, use


class Models:
    def __init__(self, bank):
        t = bank.training
        s = current(t)
        row = np.arange(len(s))
        v, y = t.value.to_numpy(), t.y.to_numpy(int)
        x = design(s, row, v)
        self.models = {
            "logit": make_pipeline(StandardScaler(), LogisticRegression(C=.2, max_iter=600)),
            "cart": DecisionTreeClassifier(max_depth=5, min_samples_leaf=50, random_state=SEED),
            "gb_feedback": tree().set_params(n_estimators=130),
            "cat": CatBoostClassifier(iterations=135, depth=6, learning_rate=.08, verbose=False,
                                      random_seed=SEED, allow_writing_files=False, thread_count=THREADS)
        }
        for model in self.models.values():
            model.fit(x, y)
        self.static = tree().set_params(n_estimators=130).fit(design(s, row, v, False), y)
        self.knn = Nearest(s, v, y)
        target, use = two_step_reward(t)
        self.q = LGBMRegressor(n_estimators=150, learning_rate=.05, num_leaves=18, min_child_samples=55,
                               random_state=SEED, n_jobs=THREADS, deterministic=True, force_col_wise=True,
                               verbosity=-1).fit(x[use], target[use])

    def score(self, s, row, v, names):
        scores = {}
        x = design(s, row, v)
        needed = set(names)
        if "combined" in needed:
            needed.update(["gb_feedback", "cat", "two_step"])
        for name, model in self.models.items():
            if name in needed:
                scores[name] = model.predict_proba(x)[:, 1]
        if "gb_static" in needed:
            scores["gb_static"] = self.static.predict_proba(design(s, row, v, False))[:, 1]
        if "knn" in needed:
            scores["knn"] = self.knn.predict(s, row, v)
        if "two_step" in needed:
            scores["two_step"] = self.q.predict(x)
        if "combined" in needed:
            scores["combined"] = .4*scores["gb_feedback"] + .3*scores["cat"] + .3*scores["two_step"]
        return scores


def score_set(bank, models, s, row, ratio, v, names=ALL):
    if not len(row):
        return {key: np.array([]) for key in names}
    scores = simple_scores(bank, s, row, ratio, v, names) if set(names) & set(SIMPLE) else {}
    if set(names)-set(SIMPLE):
        scores.update(models.score(s, row, v, names))
    return {k: scores[k] for k in names}


def restrained(choices, scores):
    # 和原动作相比，两种分类器与两步目标都看好才改变，且组合分差至少 0.03。
    base = choices.base[choices.row]
    diff = scores["combined"]-scores["combined"][base]
    valid = (np.abs(choices.value-choices.value[base]) >= 3) & (diff >= .03)
    for key in ["gb_feedback", "cat", "two_step"]:
        valid &= scores[key] > scores[key][base]+1e-8
    return choices.best(np.where(valid, diff, 0.))


def agree_again(s, opts, scores):
    """复推的近邻与六向预测同时改善才选最近一档。遇到换端只考虑向下。"""
    base = opts.base[opts.row]
    diff = opts.value-opts.value[base]
    flip = s.direction.eq("opposite").to_numpy()[opts.row]
    later = s.step.to_numpy()[opts.row] > 1
    good = (scores["knn"]-scores["knn"][base] >= .02-1e-8)
    good &= (scores["six_median"]-scores["six_median"][base] >= .5-1e-8)
    valid = later & np.where(flip, diff < 0, good)
    return opts.best(np.where(valid, 1/(1+np.abs(diff)), 0.))


def guard_knn(s, opts, scores):
    """只对复推使用近邻。换到对端只降档，同点恶化禁止加大。"""
    base = opts.base[opts.row]
    diff = opts.value-opts.value[base]
    gain = scores["knn"]-scores["knn"][base]
    flipped = s.direction.eq("opposite").to_numpy()[opts.row]
    worsening = (s.direction.eq("same") & (s["drop"] < 0)).to_numpy()[opts.row]
    good = (gain >= .02-1e-8) & ~(worsening & (diff>0))
    score = np.where(good,gain,0.)
    down = np.where(diff<0,1/(1+np.abs(diff)),0.)
    later = s.step.to_numpy()[opts.row] > 1
    return opts.best(np.where(later, np.where(flipped, down, score), 0.))


def decide(bank, models, s, original, methods=POLICIES):
    opts = bank.choices(s, original)
    use = [k for k in methods if k in ALL]
    if "restrained" in methods:
        use = sorted(set(use) | {"gb_feedback", "cat", "combined", "two_step"})
    if "agree_again" in methods:
        use = sorted(set(use) | {"knn", "six_median"})
    if "guard_knn" in methods:
        use = sorted(set(use) | {"knn"})
    scores = score_set(bank, models, s, opts.row, opts.ratio, opts.value, use)
    pick = {k: opts.best(v) for k, v in scores.items() if k in methods}
    if "original" in methods:
        pick["original"] = opts.base
    if "one_step" in methods:
        pick["one_step"] = one_step_rule(s, opts)
    for key in ["steady", "flip_only"]:
        if key in methods:
            pick[key] = one_step_rule(s, opts, key)
    if "guard_knn" in methods:
        pick["guard_knn"] = guard_knn(s, opts, scores)
    if "retest" in methods:
        pick["retest"] = on_retest(s, bank, opts)
    for key in ["cross", "dual"]:
        if key in methods:
            pick[key] = front_rule(s, bank, opts, crossing=key=="cross")
    if "next_up" in methods:
        d = opts.value-opts.value[opts.base[opts.row]]
        pick["next_up"] = opts.best(np.where(d > 0, 1/(1+np.maximum(0, d)), 0.))
    if "restrained" in methods:
        pick["restrained"] = restrained(opts, scores)
    if "agree_again" in methods:
        pick["agree_again"] = agree_again(s, opts, scores)
    return opts, pick, scores
