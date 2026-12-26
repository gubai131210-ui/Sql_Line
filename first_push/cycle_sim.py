"""最多五推的顺序模拟。真实轨迹首次分叉后，禁止使用这颗产品后续的真实记录。"""
import numpy as np
import pandas as pd
from scipy.spatial import cKDTree

from cycle_models import COMBINATIONS, REFINED, decide, location
from cycle_rules import SLOTS, cell, current
from cycle_samples import MAX_PUSH, Z
from dose_projection import COS
from models import SEED
from samples import LIMIT, MOVES, command

ENGINES = ["resample", "scaled", "anchor25", "anchor50", "anchor75"]
DEFAULT_POLICIES = ["original", "next_up", "larger", "flip_down", "one_step", "lookup", "median",
                    "last20", "self_gain", "six_median", "six_recent", "intervals", "retest",
                    "knn", "gb_feedback", "cat", "two_step", "combined", "restrained", "cross", "dual",
                    "agree_again"]


def nearest_int(z):
    return np.sign(z)*np.floor(np.abs(z)+.5+1e-9)


def rotate(z, pos):
    """选择最大绝对差的较小端为新推点。并列时优先当前相对顺序靠前的直径。"""
    j = np.argmax(np.abs(z), axis=1)
    j += 6*(z[np.arange(len(z)), j] < 0)
    idx = (j[:, None]+np.arange(6)) % 12
    return np.take_along_axis(np.column_stack([z, -z]), idx, axis=1), (pos-1+j)%12+1, j


def update(s, post, ratio, value):
    if len(s) != len(post) or (s.step >= MAX_PUSH).any():
        raise ValueError("模拟不能超过五推，且输入必须对齐")
    rotated, pos, offset = rotate(post, s.pos.to_numpy(int))
    nxt = s.copy()
    nxt["step"] = s.step+1
    nxt["pos"] = pos
    nxt["direction"] = np.select([offset==0, offset==6], ["same", "opposite"], default="other")
    nxt["prev_df"], nxt["prev_pos"] = s.df, s.pos
    nxt["prev_value"], nxt["prev_ratio"] = value, ratio
    nxt["prev_residual"] = post[:, 0]
    nxt["prev_gain"] = (s.df.to_numpy()-post[:, 0])/value
    nxt["prev_movement"] = np.linalg.norm(post-s[Z].to_numpy(), axis=1)
    nxt["drop"] = s.df.to_numpy()-rotated[:, 0]
    nxt["df"], nxt[Z] = rotated[:, 0], rotated
    return nxt


def transform(z, movement, previous, value, engine):
    if np.any(previous <= 0) or np.any(value <= 0):
        raise ValueError("不接受非正指令")
    # 近邻动作过远时限制外推，报告中另计相差超过 15% 的借用。
    shift = np.clip((value-previous)/previous, -.15, .15)
    if engine == "resample":
        delta = movement
    elif engine == "scaled":
        delta = movement*(1+shift[:, None])
    elif engine in ENGINES:
        beta = int(engine[-2:])/100
        delta = movement - beta*(shift*previous)[:, None]*COS
    else:
        raise ValueError("未知响应模型")
    return nearest_int(z+delta)


class ResponseLibrary:
    """只用折开始之前未出现停顿的前四推；第 5 推借用第 3 和 4 推作为敏感性假设。"""
    def __init__(self, history):
        self.moves = history[MOVES].to_numpy(float)
        self.v = history.value.to_numpy(int)
        s = current(history)
        coords = location(s, np.arange(len(s)), self.v)
        self.tables = {}
        for key, idx in history.groupby(["factory", history.step.clip(upper=3)]).indices.items():
            self.tables[key] = (idx, cKDTree(coords[idx]))

    def draw(self, s, v, random):
        coords = location(s, np.arange(len(s)), v)
        donor = np.zeros(len(s), int)
        for key, select in s.groupby(["factory", s.step.clip(upper=3)]).indices.items():
            if key not in self.tables:
                raise ValueError("缺少同厂、同推次组历史，不能模拟")
            ids, neighbors = self.tables[key]
            k = min(24, len(ids))
            dist, indices = neighbors.query(coords[select], k=list(range(1, k+1)), workers=2)
            weights = np.cumsum(1/(.25+dist**2), axis=1)
            rank = (weights < random[select, None]*weights[:, -1:]).sum(axis=1)
            donor[select] = ids[indices[np.arange(len(indices)), rank]]
        return self.moves[donor], self.v[donor]


class Trial:
    def __init__(self, raw, bank, models, repeats):
        if repeats < 1:
            raise ValueError("每颗至少模拟一次")
        self.bank, self.models = bank, models
        self.library = ResponseLibrary(bank.training)
        self.obs = raw.set_index(["case_no", "step"], drop=False)
        first = raw[raw.step == 1].sort_values("case_no").reset_index(drop=True)
        self.first, self.repeats = first, repeats
        self.ids = np.repeat(first.case_no.to_numpy(), repeats)
        self.random = np.random.default_rng(SEED).random((len(self.ids), MAX_PUSH))
        self.initial = current(first.loc[first.index.repeat(repeats)])
        self.initial_ratio = np.repeat(first.ratio.to_numpy(int), repeats)
        self.cache = {}

    def baseline(self, state, ids, step, prefix):
        # 仅对仍保持原前缀的产品读取当前记录。分叉后的参考动作由冻结的历史配方估计。
        ratios = self.bank.recipe[cell(state)].copy()
        if step == 1:
            ratios = self.initial_ratio[ids]
        valid = np.zeros(len(ids), bool)
        moves = np.zeros((len(ids), 6))
        if not prefix.any() or step == MAX_PUSH:
            return ratios, valid, moves
        rows = np.flatnonzero(prefix)
        idx = pd.MultiIndex.from_arrays([self.ids[ids[rows]], np.full(len(rows), step)])
        logged = self.obs.reindex(idx)
        ok = logged.before_ok.eq(True).to_numpy(dtype=bool)
        use = rows[ok]
        if len(use):
            measured = logged.loc[ok]
            if step > 1:
                for field in SLOTS:
                    state.loc[use, field] = measured[field].to_numpy()
            ratios[use] = measured.ratio.to_numpy(int)
            valid[use] = measured.clean.to_numpy(bool)
            moves[use] = measured[MOVES].to_numpy()
        return ratios, valid, moves

    def choose(self, state, original, method, step):
        if method == "original":
            return original, command(state.df.to_numpy(int), original)
        if step == 1 and method in self.cache:
            return self.cache[method]
        if method in COMBINATIONS or method in REFINED:
            field, method = COMBINATIONS.get(method) or REFINED[method]
            if step == 1:
                if field is None:
                    return original, command(state.df.to_numpy(int), original)
                r = np.repeat(self.first[field].to_numpy(int), self.repeats)
                return r, command(state.df.to_numpy(int), r)
        opts, pick, _ = decide(self.bank, self.models, state, original, [method])
        result = opts.ratio[pick[method]], opts.value[pick[method]]
        if step == 1:
            self.cache[method] = result
        return result

    def cache_first(self, methods):
        # 每种响应假设及每次重复所看到的首推输入完全相同。
        s = current(self.first)
        opts, picks, _ = decide(self.bank, self.models, s, self.first.ratio.to_numpy(int), methods)
        for name, ix in picks.items():
            self.cache[name] = (np.repeat(opts.ratio[ix], self.repeats), np.repeat(opts.value[ix], self.repeats))

    def move(self, s, value, reference, known, moves, u, engine):
        origin = command(s.df.to_numpy(int), reference).copy()
        borrowed = ~known
        if borrowed.any():
            donors = s.loc[borrowed].reset_index(drop=True)
            picked, v = self.library.draw(donors, value[borrowed], u[borrowed])
            moves[borrowed], origin[borrowed] = picked, v
        far = borrowed & (np.abs(value-origin)*100 > 15*origin)
        post = transform(s[Z].to_numpy(), moves, origin, value, engine)
        return post, int(borrowed.sum()), int(far.sum())

    def run(self, method, engine, *, cut=None):
        ids = np.arange(len(self.ids))
        hit = np.zeros(len(ids), int)
        changed = np.zeros(len(ids), int)
        switch = np.full(len(ids), MAX_PUSH+1, int)
        if cut is None:
            cut = switch
        active = self.initial.copy()
        prefix = np.full(len(ids), engine.startswith("anchor"), bool)
        borrowed, far, total, flipped = 0, 0, 0, 0
        for step in range(1, MAX_PUSH+1):
            ref, known, moves = self.baseline(active, ids, step, prefix)
            ratio, value = self.choose(active, ref, method, step)
            different = value != command(active.df.to_numpy(int), ref)
            switched = ids[different]
            switch[switched] = np.minimum(switch[switched], step)
            changed[ids] += different
            total += len(ids)
            post, count, distant = self.move(active, value, ref, known, moves, self.random[ids, step-1], engine)
            borrowed, far = borrowed+count, far+distant
            flipped += int((post[:, 0] < -LIMIT).sum())
            passed = np.max(np.abs(post), axis=1) <= LIMIT
            hit[ids[passed]] = step
            if step == MAX_PUSH or passed.all():
                break
            remain = ~passed
            ids = ids[remain]
            # 配对基线也在策略首次分叉之后放弃真实后续结果，避免两边使用不同的模拟长度。
            prefix = (known & ~different)[remain] & (step < cut[ids])
            active = update(active.loc[remain].reset_index(drop=True), post[remain],
                            ratio[remain], value[remain])
        return hit, dict(changed=changed.sum(), attempts=total, borrowed=borrowed, far=far,
                         reverse=flipped, switch=switch)


def trial_result(trial, method, engine, hit, stats, baseline):
    stats = {k: v for k, v in stats.items() if k != "switch"}
    counts = {f"pass{i}": int((hit==i).sum()) for i in range(1, MAX_PUSH+1)}
    rates = {f"rate{i}": np.mean((hit>0) & (hit<=i)) for i in range(1, MAX_PUSH+1)}
    delta = (hit==1).astype(int)-(baseline==1).astype(int)
    return dict(method=method, engine=engine, products=len(trial.first), repeats=trial.repeats,
                n=len(hit), failed=int((hit==0).sum()), **counts, **rates, **stats,
                first_new=int((delta>0).sum()), first_lost=int((delta<0).sum()),
                mean_attempts=np.mean(np.where(hit==0, MAX_PUSH, hit)),
                loss5=int(((hit==0)&(baseline>0)).sum()),
                rescue5=int(((hit>0)&(baseline==0)).sum()))


def paired_result(trial, method, engine, hit, stats, baseline, base_stats, daily):
    switch = stats["switch"]
    control, control_stats = baseline, base_stats
    if engine.startswith("anchor") and np.any(switch < MAX_PUSH):
        control, control_stats = trial.run("original", engine, cut=switch)
    if not np.array_equal(hit[switch>MAX_PUSH], control[switch>MAX_PUSH]):
        raise ValueError("没有换指令的样本在配对基线和候选间应当完全一致")
    row = trial_result(trial, method, engine, hit, stats, control)
    row["affected"] = int((switch <= MAX_PUSH).sum())
    row["base_attempts"], row["base_reverse"] = control_stats["attempts"], control_stats["reverse"]
    date = trial.first.started.dt.normalize().to_numpy()
    band = ((trial.first.df.to_numpy(int)-26)//5)*5+26
    data = pd.DataFrame(dict(day=date, lower=band, products=1))
    for i in range(1, MAX_PUSH+1):
        got = (hit > 0) & (hit <= i)
        orig = (control > 0) & (control <= i)
        row[f"base{i}"] = orig.mean()
        row[f"delta{i}"] = got.mean()-orig.mean()
        diff = got.astype(int)-orig.astype(int)
        data[f"d{i}"] = diff.reshape(len(date),trial.repeats).mean(axis=1)
        if i in (1, 3, 5):
            data[f"lost{i}"] = (diff<0).reshape(len(date),trial.repeats).mean(axis=1)
            data[f"gained{i}"] = (diff>0).reshape(len(date),trial.repeats).mean(axis=1)
    if daily is not None:
        grouped = data.groupby(["day", "lower"]).sum().reset_index()
        daily.extend(dict(method=method, engine=engine, **item) for item in grouped.to_dict("records"))
    return row


def supported_factories(raw, bank):
    # 只模拟在训练段具备相应厂别各推次历史的产品，覆盖率另按分母核查。
    counts = bank.training.groupby(["factory", bank.training.step.clip(upper=3)]).size().unstack(fill_value=0)
    factories = counts.reindex(columns=[1, 2, 3], fill_value=0).min(axis=1)
    return raw[raw.factory.isin(factories[factories>=12].index)]


def simulate(raw, bank, models, repeats, methods=DEFAULT_POLICIES, engines=ENGINES, daily=None):
    usable = supported_factories(raw, bank)
    if usable.empty:
        return
    trial = Trial(usable, bank, models, repeats)
    trial.cache_first(methods)
    methods = [*methods, *(key for key, (field, _) in COMBINATIONS.items() if field in raw)]
    for engine in engines:
        baseline, base_stats = trial.run("original", engine)
        yield paired_result(trial, "original", engine, baseline, base_stats, baseline, base_stats, daily)
        for method in methods:
            if method == "original":
                continue
            hit, stats = trial.run(method, engine)
            yield paired_result(trial, method, engine, hit, stats, baseline, base_stats, daily)
