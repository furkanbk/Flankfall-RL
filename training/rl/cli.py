"""`python -m rl <command>` — the whole training workflow (RL-DESIGN §10.5.2).

    train --hours N        resume / start / branch automatically, then run detached for N hours
    status                 current run, step, Elo, time left, last checkpoint, warnings
    stop                   graceful stop (final checkpoint + ONNX export)
    diff                   what changed between the current run's build and the latest build
    evaluate --matches N   latest model vs the fixed scripted commander on the held-out (authored) layout
    record-demos           scripted-vs-scripted demonstrations for behaviour cloning
    duel --red S --blue S  scripted style vs scripted style (rush|bait|raider): validate a teacher before cloning it
    canary                 fixed-seed scripted matches on the latest build (drift check, §9.7)
    ingest                 match logs → Postgres, trajectories → Parquet
    report                 ingest, then rebuild report/flankfall_thesis.html (the thesis page) from the database
    backup                 checkpoints + pool + runs + config + Parquet + DB dump → one zip in backup_dir (also after every session)
    restore [zip] [--force]  unpack a backup (default: newest) and load its DB dump
    db up|down|migrate|status
    doctor                 check the whole setup
    verify-env             connect to the latest build through mlagents_envs, check specs, take random steps (no training)
    tensorboard            print the TensorBoard command
"""
from __future__ import annotations

import argparse
import json
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

from rl import fingerprint, launcher, paths, procs, runs
from rl.tactics import format_tactics, tactics_summary


def _out(msg: str = "") -> None:
    print(msg, flush=True)


def _need_build() -> dict:
    b = fingerprint.latest_build()
    if b is None:
        raise SystemExit("No training build. In Unity: Tools ▸ RL ▸ Build Training Player.")
    return b


# ============================================================================ train / status / stop

def cmd_train(a) -> int:
    paths.ensure_dirs()
    running = launcher.supervisor_running()
    if running:
        _out(f"A session is already running: {running['run_id']} session {running['session_no']} (until {running['deadline']}). "
             "Use `status` or `stop`.")
        return 1

    crashed, note = launcher.previous_session_crashed()
    if crashed:
        _out(note)
        launcher.mark_crashed_session()

    build = _need_build()
    errors = launcher.preflight(build)
    if errors:
        _out("Cannot start — fix these first:")
        for e in errors:
            _out("  • " + e)
        return 2

    if not a.skip_canary and not (Path(build["build_dir"]) / "canary.json").exists():
        _out("New build without a canary result — running the canary first (fixed-seed scripted matches, §9.7)…")
        rc = run_canary(build, a.canary_matches)
        if rc != 0:
            _out("Canary failed to run; continuing (check the build with `rl canary`).")

    if a.from_checkpoint and a.fresh:
        _out("--from-checkpoint and --fresh contradict each other (one starts from trained weights). Not started.")
        return 2
    plan = (launcher.decide_from_checkpoint(build, a.from_checkpoint) if a.from_checkpoint
            else launcher.decide(build, fresh=a.fresh))
    for line in plan.lines:
        _out(line)
    if plan.needs_confirmation and not a.yes:
        if not sys.stdin.isatty():
            _out("Confirmation needed. Re-run with --yes to accept.")
            return 3
        try:
            answer = input("Proceed? [y/N] ")
        except EOFError:   # a console that reports a TTY but has no input (e.g. an agent's shell)
            _out("Confirmation needed. Re-run with --yes to accept.")
            return 3
        if answer.strip().lower() not in ("y", "yes"):
            _out("Nothing started.")
            return 0

    if a.bc and demo_dir_for(build["fingerprint"]) is None:
        _out("--bc: no demonstrations recorded for this build yet — run `rl record-demos` first. Not started.")
        return 2
    if (a.label or a.note) and plan.run is not None:
        _out("Note: --label/--note describe a NEW run; this session resumes an existing one — use `rl note` instead.")
    network = None
    if a.widen:
        network = _widen_plan(plan, build, a.widen)
        if network is None:
            return 2
    run = launcher.materialize(plan, notes=a.note or "", label=a.label or "", network=network)
    try:
        from rl import db
        db.register_build(build["fingerprint"])
        db.upsert_run(run, None)
    except Exception:
        pass

    envs = a.envs or int(paths.local().get("default_envs", 4))
    pid = launcher.start_supervisor(run, plan, a.hours, envs, a.base_port, bc=a.bc, no_bc=a.no_bc,
                                    bc_strength=a.bc_strength)
    # Mirrors the supervisor's rule: fresh runs clone; a run whose first session cloned keeps cloning on resume.
    started_cloning = bool(run["sessions"]) and bool(run["sessions"][0].get("bc"))
    cloning = (plan.mode == "fresh" or a.bc or (plan.mode == "resume" and started_cloning)) and not a.no_bc
    verb = {"resume": "Resuming", "fresh": "Starting", "initialize": "Starting"}[plan.mode]
    step = runs.last_step(run["run_id"])
    elo = runs.elo(run["run_id"])
    ck = runs.latest_checkpoint(run["run_id"])
    ck_age = ""
    if ck is not None:
        mins = (time.time() - ck.stat().st_mtime) / 60
        ck_age = f" · last checkpoint {mins / 60:.1f}h ago" if mins >= 60 else f" · last checkpoint {mins:.0f} min ago"
    until = datetime.now().astimezone() + __import__("datetime").timedelta(hours=a.hours)
    _out(f"{verb} run {run['run_id']} (session {len(run['sessions']) + 1})"
         + (f", initialised from {plan.init_from}" if plan.mode == "initialize" else "")
         + (" — behaviour cloning from recorded demonstrations" if cloning and _has_demos(run) else "") + ".")
    _out(f"Step {step:,}" + (f" (global {runs.global_step(run, step):,})" if runs.step_offset(run) else "")
         + (f" · Elo {elo:.0f}" if elo else "") + ck_age)
    _out(f"Training for {a.hours:g}h, {envs} envs. Will stop gracefully at {until:%H:%M}. Supervisor pid {pid}.")
    _out("`rl status` to follow, `rl stop` to end early (a final checkpoint is always written).")
    return 0


def _widen_plan(plan, build: dict, new_units: int) -> dict | None:
    """`train --from-checkpoint RUN@STEP --widen N`: widen that checkpoint to N hidden units (rl/widen.py), prove the
    widened network makes the same decisions on recorded observations, and make it the new run's starting point.
    The source checkpoint is only read. Returns the run's `network` record, or None (nothing started)."""
    from rl import widen
    if plan.mode != "initialize" or not plan.init_checkpoint:
        _out("--widen needs --from-checkpoint RUN@STEP (the checkpoint to widen). Not started.")
        return None
    old = runs.hidden_units(plan.previous)
    if new_units <= old or new_units % old:
        _out(f"--widen {new_units}: must be a multiple of the current width {old}. Not started.")
        return None
    demo_dir = demo_dir_for(build["fingerprint"])
    demo = next(iter(sorted(Path(demo_dir).glob("*.demo"))), None) if demo_dir else None
    if demo is None:
        _out("--widen: no recorded demonstrations for this build to verify the widened network on "
             "(run `rl record-demos` first). Not started.")
        return None
    src = Path(plan.init_checkpoint["path"])
    dst = paths.STATE / "init_checkpoints" / f"{plan.init_from}-{plan.init_checkpoint['step']}-h{new_units}.pt"
    changed = widen.widen_checkpoint(src, dst, old, new_units)
    res = widen.verify(src, dst, demo, old, new_units)
    worst = max(v for k, v in res.items() if k.endswith("_diff"))
    _out(f"Widened {plan.init_from}@{plan.init_checkpoint['step']:,}: {old} → {new_units} hidden units "
         f"({len(changed)} tensors). Same decisions on {res['samples']} recorded states: largest difference "
         f"{worst:.1e} (action probability {res['actor_max_abs_prob_diff']:.1e}, value "
         f"{res['critic_value_max_abs_diff']:.1e}).")
    if worst > widen.TOLERANCE:
        _out(f"The widened network does NOT reproduce the original (tolerance {widen.TOLERANCE:.0e}). Not started.")
        return None
    plan.init_checkpoint = {**plan.init_checkpoint, "path": str(dst)}
    return {"hidden_units": new_units, "widened_from_units": old,
            "source_checkpoint": f"{plan.init_from}@{plan.init_checkpoint['step']}", "source_path": str(src),
            "verification": res}


def demo_dir_for(fp: dict):
    from rl.supervisor import demo_dir_for as _d
    return _d(fp)


def _has_demos(run: dict) -> bool:
    from rl.supervisor import demo_dir_for
    return demo_dir_for(run["fingerprint"]) is not None


def cmd_status(a) -> int:
    if not paths.STATUS_FILE.exists():
        _out("No training session has run yet.")
        return 0
    st = json.loads(paths.STATUS_FILE.read_text(encoding="utf-8"))
    alive = procs.pid_alive(st.get("pid"))
    state = st.get("state")
    if state in ("running", "starting", "stopping") and not alive:
        state = "crashed (supervisor gone — the next `rl train` resumes from the last checkpoint)"
    _out(f"Run {st.get('run_id')} · session {st.get('session_no')} · {state}")
    if st.get("steps") is not None:
        _out(f"Step {st['steps']:,}"
             + (f" (global {st['global_steps']:,})" if st.get("global_steps") and st["global_steps"] != st["steps"] else "")
             + (f" · {st['steps_per_min']:,} steps/min" if st.get("steps_per_min") else "")
             + (f" · Elo {st['elo']:.0f}" if st.get("elo") else ""))
    if st.get("deadline") and state.startswith(("running", "starting")):
        left = datetime.fromisoformat(st["deadline"]) - datetime.now(timezone.utc)
        _out(f"Time left: {max(0, int(left.total_seconds() // 60))} min (stops gracefully at {datetime.fromisoformat(st['deadline']).astimezone():%H:%M})")
    run_id = st.get("run_id")
    ck = runs.latest_checkpoint(run_id) if run_id else None
    if ck is not None:
        _out(f"Last checkpoint: {ck.name} ({(time.time() - ck.stat().st_mtime) / 60:.0f} min ago)")
    if st.get("stop_reason"):
        _out(f"Ended: {st['stop_reason']}" + (f" · {st['ingest']}" if st.get("ingest") else ""))
    from rl import backup
    lb = backup.latest()
    _out(f"Last backup: {lb.name} ({(time.time() - lb.stat().st_mtime) / 3600:.1f} h ago)" if lb
         else f"Last backup: none yet in {backup.backup_dir()} (`rl backup`)")
    for w in st.get("warnings", []):
        _out("⚠ " + w)
    if run_id and (runs.run_dir(run_id) / "run.json").exists():
        run = runs.load(run_id)
        done = [s for s in run["sessions"] if s.get("ended_at")]
        hours = sum((datetime.fromisoformat(s["ended_at"]) - datetime.fromisoformat(s["started_at"])).total_seconds() for s in done) / 3600
        crashes = sum(1 for s in run["sessions"] if s.get("stop_reason") == "crash")
        _out(f"Run total: {hours:.1f}h over {len(done)} sessions, {crashes} crash{'es' if crashes != 1 else ''}.")
        if run.get("initialized_from"):
            _out(_lineage_line(run, st.get("steps")))
    return 0


def _lineage_line(run: dict, step: int | None) -> str:
    """The policy's whole history across initialised runs: global steps, hours and sessions."""
    chain = runs.chain(run)
    sessions = [s for r in chain for s in r["sessions"] if s.get("ended_at")]
    hours = sum((datetime.fromisoformat(s["ended_at"]) - datetime.fromisoformat(s["started_at"])).total_seconds()
                for s in sessions) / 3600
    return (f"Lineage: {' → '.join(r['run_id'] for r in chain)} · global step {runs.global_step(run, step):,} · "
            f"{hours:.1f}h over {len(sessions)} sessions")


def cmd_stop(a) -> int:
    st = launcher.supervisor_running()
    if not st:
        _out("No session is running.")
        return 0
    paths.STOP_FILE.write_text("user", encoding="utf-8")
    _out(f"Stop requested for {st['run_id']} session {st['session_no']}. The trainer saves a final checkpoint and exits "
         "(usually within a minute). `rl status` shows when it is done.")
    return 0


def cmd_diff(a) -> int:
    build = _need_build()
    cur_id = runs.current_id()
    if not cur_id:
        _out("No run yet; nothing to compare against.")
        return 0
    run = runs.load(cur_id)
    old = fingerprint.build_fingerprint(run["build_dir"])
    v = fingerprint.compare(old, build["fingerprint"], limit=200)
    if v.identical:
        same_build = Path(run["build_dir"]).resolve() == Path(build["build_dir"]).resolve()
        _out(f"No game changes since run {cur_id}." + ("" if same_build else " (The level changed; that never blocks a resume.)"))
    else:
        _out(f"Changes since run {cur_id}:")
        for line in v.lines:
            _out(line)
    return 0


# ============================================================================ canary / demos / eval

def _player(build: dict, extra: list[str], log_root: Path) -> list[str]:
    return [str(Path(build["build_dir"]) / paths.EXE_NAME), "-batchmode", "-nographics",
            "-logFile", str(log_root / "player.log"), "--rl-log-root", str(log_root), *extra]


def run_canary(build: dict, matches: int) -> int:
    out_root = Path(build["build_dir"]) / "canary_run"
    out_root.mkdir(parents=True, exist_ok=True)
    args = _player(build, ["--rl-mode", "canary", "--rl-matches", str(matches), "--rl-seed", "12345"], out_root)
    t0 = time.time()
    r = subprocess.run(args, timeout=3600)
    result = out_root / "canary" / "canary.json"
    if r.returncode != 0 or not result.exists():
        _out(f"Canary run failed (exit {r.returncode}); see {out_root / 'player.log'}")
        return 1
    dst = Path(build["build_dir"]) / "canary.json"
    dst.write_bytes(result.read_bytes())
    s = launcher.canary_summary(dst)
    _out(f"Canary: {s['matches']} matches in {time.time() - t0:.0f}s — mean {s['mean_seconds']:.0f}s, red {s['red_win']:.0%} / "
         f"blue {s['blue_win']:.0%} / draw {s['draw']:.0%}, deaths {s['mean_deaths']:.1f}, zone flips {s['mean_zone_flips']:.1f}")
    prev = launcher.previous_canary(Path(build["build_dir"]))
    if prev is not None:
        drift = launcher.canary_drift(s, launcher.canary_summary(prev))
        if drift:
            _out("⚠ Canary drift vs the previous build — the game PLAYS differently even if hashes matched "
                 "(Unity/package upgrade? unhashed dependency?):")
            for d in drift:
                _out("   " + d)
        else:
            _out("Canary matches the previous build within tolerance.")
    return 0


def cmd_canary(a) -> int:
    return run_canary(_need_build(), a.matches)


def curriculum_stages() -> list[dict]:
    """The episode settings of each curriculum stage, read from commander.yaml (lesson k of every parameter; a
    parameter with fewer lessons keeps its last one). zone_count 0 = varied (the player draws 1/3/5)."""
    import yaml
    cfg = yaml.safe_load(paths.TRAIN_CONFIG.read_text(encoding="utf-8"))
    params = cfg.get("environment_parameters") or {}
    lessons = {k: [l["value"] for l in (v.get("curriculum") or [])] for k, v in params.items() if isinstance(v, dict)}
    n = max((len(v) for v in lessons.values()), default=0)
    stages = []
    for k in range(n):
        pick = {name: vals[min(k, len(vals) - 1)] for name, vals in lessons.items() if vals}
        stages.append({"match_seconds": int(pick.get("match_seconds", 600)), "army_budget": int(pick.get("army_budget", 50)),
                       "zone_count": int(pick.get("zone_count", 0))})
    return stages


def cmd_record_demos(a) -> int:
    """Scripted-vs-scripted demonstrations for behaviour cloning (RL-DESIGN §3.5 step 1).

    Recorded at EVERY curriculum stage (players are dealt round-robin to the stages), because behaviour cloning only
    helps in situations the demonstrations cover: a fresh policy spends its first hours on short one-zone games, and
    demos of full games alone taught it nothing it could use there (28.09, commander_005).
    """
    build = _need_build()
    paths.ensure_dirs()
    fp = build["fingerprint"]
    d = paths.DEMO_LOGS / f"{fingerprint.short(fp['rules_hash'])}_{fingerprint.short(fp['obs_hash'])}"
    old = list(d.glob("*.demo")) if d.exists() else []
    if old and not a.keep_old:
        arch = paths.DEMO_LOGS / "_archive" / f"{d.name}-{datetime.now():%Y%m%d-%H%M%S}"
        arch.mkdir(parents=True, exist_ok=True)
        for f in old:
            f.rename(arch / f.name)
        _out(f"Archived {len(old)} earlier demonstration files → {arch} (not used for cloning; nothing deleted).")
    stages = curriculum_stages() or [{"match_seconds": 600, "army_budget": 50, "zone_count": 0}]
    per = max(1, a.matches // a.procs)
    procs_ = []
    base = int(time.time()) % 100000
    for i in range(a.procs):
        st = stages[i % len(stages)]
        root = paths.LOGS
        args = _player(build, ["--rl-mode", "record", "--rl-matches", str(per), "--rl-seed", str(base + i * 1000),
                               "--rl-match-seconds", str(st["match_seconds"]), "--rl-budget", str(st["army_budget"]),
                               "--rl-zones", str(st["zone_count"])], root)
        args[args.index("-logFile") + 1] = str(paths.STATE / f"record_{i}.log")
        procs_.append(subprocess.Popen(args))
        _out(f"  player {i}: {per} matches at stage {i % len(stages)} — {st['match_seconds']} s, budget {st['army_budget']}, "
             f"zones {st['zone_count'] or 'varied'}")
    _out(f"Recording {per * a.procs} matches across {a.procs} headless players…")
    for p in procs_:
        p.wait()
    files = list(d.glob("*.demo")) if d.exists() else []
    _out(f"Demonstrations: {len(files)} files, {sum(f.stat().st_size for f in files) / 1e6:.1f} MB in {d}")
    if files:
        good, detail = _demo_alignment(d)
        _out(("Label check OK: " if good else "LABEL CHECK FAILED: ") + detail)
        if not good:
            return 1
    _out("A fresh run clones them automatically and keeps cloning on every resume (`--no-bc` stops it); "
         "`train --bc` clones them in any session.")
    return 0 if files else 1


def cmd_duel(a) -> int:
    """Scripted STYLE vs scripted STYLE (no trainer): does a new teacher beat the existing one?

    A teacher is only worth cloning if it wins — a bait-and-flank teacher that loses to the zone rush would teach
    losing, or show that the rules do not reward the manoeuvre (Training/runs/DECISIONS.md, 02.10). Sides are swapped
    on half the maps by the game itself, so RED/BLUE are styles, not positions. Match logs are written (mode "duel"),
    nothing else.
    """
    build = _need_build()
    paths.ensure_dirs()
    red_tag = a.red + ("+arty" if a.red_buy == "artillery" else "")
    blue_tag = a.blue + ("+arty" if a.blue_buy == "artillery" else "")
    duel_id = f"duel-{red_tag}-vs-{blue_tag}-{datetime.now():%Y%m%d-%H%M%S}"
    stage_args: list[str] = []
    stage_desc = "full game"
    if a.stage is not None:
        stages = curriculum_stages()
        st = stages[max(0, min(a.stage, len(stages) - 1))]
        stage_args = ["--rl-match-seconds", str(st["match_seconds"]), "--rl-budget", str(st["army_budget"]),
                      "--rl-zones", str(st["zone_count"])]
        stage_desc = f"stage {a.stage} ({st['match_seconds']} s, budget {st['army_budget']}, zones {st['zone_count'] or 'varied'})"
    per = max(1, a.matches // a.procs)
    base = int(time.time()) % 100000
    procs_ = []
    for i in range(a.procs):
        args = _player(build, ["--rl-mode", "duel", "--rl-matches", str(per), "--rl-seed", str(base + i * 1000),
                               "--rl-red-style", a.red, "--rl-blue-style", a.blue, "--rl-layout", "random",
                               "--rl-red-buy", a.red_buy, "--rl-blue-buy", a.blue_buy,
                               "--rl-run-id", duel_id] + stage_args, paths.LOGS)
        args[args.index("-logFile") + 1] = str(paths.STATE / f"duel_{i}.log")
        procs_.append(subprocess.Popen(args))
    _out(f"Duel {red_tag} (red) vs {blue_tag} (blue) — {stage_desc}, random layouts, {per * a.procs} matches on {a.procs} players…")
    for p in procs_:
        p.wait()
    wins = losses = draws = 0
    tactics: list[dict] = []
    reasons: dict[str, int] = {}
    for f in paths.MATCH_LOGS.glob("*.ndjson"):
        with f.open(encoding="utf-8") as fh:
            if duel_id not in fh.readline():
                continue
        for line in f.open(encoding="utf-8"):
            if '"e":"match_end"' not in line:
                continue
            p = json.loads(line)["p"]
            if p.get("aborted"):
                continue
            if p.get("tactics"):
                tactics.append(p["tactics"])
            if p.get("is_draw"):
                draws += 1
                continue
            red_won = p.get("winner") == "red"
            wins += red_won
            losses += not red_won
            key = f"{'red' if red_won else 'blue'} by {p.get('reason')}"
            reasons[key] = reasons.get(key, 0) + 1
    n = wins + losses + draws
    if n == 0:
        _out(f"No completed duel matches found (player logs: {paths.STATE / 'duel_0.log'}).")
        return 1
    _out(f"{red_tag} vs {blue_tag}: {wins}W {losses}L {draws}D over {n} — {red_tag} win rate {(wins + 0.5 * draws) / n:.0%}")
    _out("  outcomes: " + ", ".join(f"{k} {v}" for k, v in sorted(reasons.items())))
    summary = tactics_summary(tactics)
    if summary:
        _out(format_tactics(summary, n_matches=len(tactics), columns=(a.red, a.blue)))
    return 0


def _demo_alignment(d: Path) -> tuple[bool, str]:
    """Behaviour cloning reads demos through rl.demo_fix (ML-Agents records the PREVIOUS action). The scripted teacher
    moves every army on its first order, so aligned labels at match start must be mostly MOVE (unfixed: 0%)."""
    from rl import demo_fix
    n, share = demo_fix.start_move_share(str(d))
    good = n > 0 and share >= 0.8
    return good, f"{100 * share:.0f}% MOVE on {n} match-start steps (teacher: ~100%; the one-step offset bug reads 0%)"


def cmd_evaluate(a) -> int:
    build = _need_build()
    run_id = a.run or runs.current_id()
    if not run_id or not runs.has_checkpoint(run_id):
        _out("No trained checkpoint to evaluate yet.")
        return 1
    # The fixed opponent is the Rush style; another style (decision 14.10) is tagged into the id, so the report and the
    # skill curve never mix opponents.
    style = a.style or "rush"
    eval_id = f"{run_id}-eval-{datetime.now():%Y%m%d-%H%M}" if style == "rush" else f"{run_id}-eval-{style}-{datetime.now():%Y%m%d-%H%M}"
    # --stage N: play the scripted commander at curriculum stage N's settings (game length, army budget, zone count)
    # on RANDOM layouts — the authored held-out layout always has three zones. This is how a run is judged while it is
    # still in an early stage (RL-DESIGN §3.5); without --stage it is the full game on the held-out layout.
    stage_args: list[str] = []
    layout = a.layout
    stage_desc = "full game" if style == "rush" else f"full game vs {style}"
    if a.stage is not None:
        stages = curriculum_stages()
        st = stages[max(0, min(a.stage, len(stages) - 1))]
        stage_args = ["--rl-match-seconds", str(st["match_seconds"]), "--rl-budget", str(st["army_budget"]),
                      "--rl-zones", str(st["zone_count"])]
        layout = "random"
        stage_desc = f"stage {a.stage} ({st['match_seconds']} s, budget {st['army_budget']}, zones {st['zone_count'] or 'varied'})"
    # The evaluated run's own network width: with the fixed config's width a widened checkpoint would not load and
    # mlagents would evaluate a RANDOMLY initialised network without failing (strict=False).
    import yaml
    eval_cfg = yaml.safe_load(paths.EVAL_CONFIG.read_text(encoding="utf-8"))
    eval_cfg["behaviors"][paths.BEHAVIOR].setdefault("network_settings", {})["hidden_units"] = runs.hidden_units(runs.load(run_id))
    eval_cfg_path = paths.STATE / f"eval_config_{eval_id}.yaml"
    eval_cfg_path.parent.mkdir(parents=True, exist_ok=True)
    eval_cfg_path.write_text(yaml.safe_dump(eval_cfg, sort_keys=False), encoding="utf-8")
    args = [procs.python_exe(), "-m", "rl.mlagents_entry", str(eval_cfg_path), "--run-id", eval_id,
            "--results-dir", str(paths.RESULTS), "--initialize-from", run_id, "--inference",
            "--env", str(Path(build["build_dir"]) / paths.EXE_NAME), "--num-envs", "1", "--no-graphics",
            "--timeout-wait", "180", "--max-lifetime-restarts", "0",
            "--env-args", "--rl-mode", "eval", "--rl-matches", str(a.matches), "--rl-layout", layout,
            "--rl-log-root", str(paths.LOGS), "--rl-run-id", eval_id] + stage_args
    if style != "rush":
        args += ["--rl-blue-style", style]   # eval: Red = the policy, Blue = the scripted commander
    import os
    env = os.environ.copy()
    env["PYTHONPATH"] = str(paths.TRAINING)
    _out(f"Evaluating {run_id} vs the scripted commander — {stage_desc}, {layout} layout ({a.matches} matches)…")
    subprocess.run(args, cwd=str(paths.TRAINING), env=env)   # ends when the player quits after N matches
    wins = losses = draws = 0
    tactics: list[dict] = []
    for f in paths.MATCH_LOGS.glob("*.ndjson"):
        head = f.open(encoding="utf-8").readline()
        if eval_id not in head:
            continue
        for line in f.open(encoding="utf-8"):
            if '"e":"match_end"' in line:
                p = json.loads(line)["p"]
                if p.get("aborted"):
                    continue
                if p.get("tactics"):
                    tactics.append(p["tactics"])
                if p.get("is_draw"):
                    draws += 1
                elif p.get("winner") == "red":
                    wins += 1
                else:
                    losses += 1
    n = wins + losses + draws
    if n == 0:
        _out("No completed evaluation matches found.")
        return 1
    _out(f"Policy vs scripted ({stage_desc}, {layout} layout): {wins}W {losses}L {draws}D over {n} — win rate {(wins + 0.5 * draws) / n:.0%}")
    summary = tactics_summary(tactics)
    if summary:
        _out(format_tactics(summary, n_matches=len(tactics)))
    try:
        runs.add_evaluation(run_id, {"eval_id": eval_id, "step": runs.last_step(run_id), "layout": f"{layout}, {stage_desc}",
                                     "wins": wins, "losses": losses, "draws": draws, "note": a.note or "",
                                     "tactics": summary})
        _out(f"Recorded on {run_id} (see runs/LINEAGE.md).")
    except Exception as ex:
        _out(f"(could not record the result on the run: {ex.__class__.__name__})")
    return 0


def cmd_note(a) -> int:
    """Add a timestamped journal entry to a run (default: the current run)."""
    run_id = a.run or runs.current_id()
    if not run_id:
        _out("No run yet.")
        return 1
    runs.add_note(run_id, " ".join(a.text))
    _out(f"Noted on {run_id}. History: runs/LINEAGE.md")
    return 0


# ============================================================================ data

def cmd_ingest(a) -> int:
    from rl import db, ingest
    try:
        conn = db.connect()
    except Exception as e:
        _out(f"Database unavailable ({e.__class__.__name__}). Start it with `rl db up`.")
        return 1
    conn.autocommit = True
    s = ingest.ingest_matches(conn)
    m = ingest.ingest_training_metrics(conn)
    n = db.flush_session_spool()
    conn.close()
    t = ingest.ingest_trajectories()
    _out(f"Matches: {s['ingested']} ingested ({s['aborted']} aborted), {s['duplicates']} already present, "
         f"{s['rejected']} rejected, {s['stale_tmp']} stale .tmp recovered. Sessions from spool: {n}.")
    _out(f"Training curves: {m['points']:,} points from {m['files']} new/grown TensorBoard files.")
    _out(f"Trajectories: {t['files']} files → Parquet ({t['decisions']:,} decisions), {t['rejected']} rejected.")
    return 0


def cmd_report(a) -> int:
    """Ingest everything new, then rebuild the thesis page from the database."""
    from rl import db, ingest, report
    try:
        conn = db.connect()
    except Exception as e:
        _out(f"Database unavailable ({e.__class__.__name__}). Start it with `rl db up`.")
        return 1
    conn.autocommit = True
    s = ingest.ingest_matches(conn)
    m = ingest.ingest_training_metrics(conn)
    r = report.build(conn)
    conn.close()
    _out(f"Ingested {s['ingested']} matches, {m['points']:,} curve points.")
    _out(f"Report: {r['path']} ({r['mb']:.1f} MB) · {r['matches']:,} matches · {r['evals']} evaluations, latest {r['last_eval']}")
    return 0


def cmd_backup(a) -> int:
    from rl import backup
    if launcher.supervisor_running():
        _out("A session is running; checkpoints may be mid-write. Every session ends with an automatic backup — "
             "or `rl stop` first.")
        return 1
    backup.create(reason="manual", log=_out)
    return 0


def cmd_restore(a) -> int:
    from rl import backup
    if launcher.supervisor_running():
        _out("A session is running — `rl stop` it before restoring.")
        return 1
    z = Path(a.zip) if a.zip else backup.latest()
    if z is None or not z.exists():
        _out(f"No backup found ({a.zip or backup.backup_dir()}).")
        return 1
    existing = backup.existing_state()
    if existing and not a.force:
        _out(f"Refusing to restore {z.name}: this machine already has " + ", ".join(existing) + ".")
        _out("Re-run with --force to overwrite them with the backup (files not in the backup are kept).")
        return 1
    backup.restore(z, log=_out)
    _out("Builds are not backed up: in Unity run Tools > RL > Build Training Player (same code → same fingerprint), "
         "then `rl train` resumes.")
    return 0


def cmd_db(a) -> int:
    from rl import db
    if a.action == "up":
        db.up()
        _out("Postgres is up (127.0.0.1:" + db.env()["RL_DB_PORT"] + "), schema migrated.")
        a.action = "status"
    if a.action == "down":
        r = db.compose("stop")
        _out(r.stdout or r.stderr)
        return r.returncode
    if a.action == "migrate":
        _out("Applied: " + (", ".join(db.migrate()) or "nothing (up to date)"))
        return 0
    if a.action == "status":
        try:
            for k, v in db.status().items():
                _out(f"  {k}: {v}")
        except Exception as e:
            _out(f"Database unavailable: {e}")
            return 1
    return 0


# ============================================================================ checks

def cmd_doctor(a) -> int:
    ok = True

    def check(label: str, good: bool, detail: str = "") -> None:
        nonlocal ok
        ok &= good
        _out(f"  {'✓' if good else '✗'} {label}" + (f" — {detail}" if detail else ""))

    loc = paths.local()
    py = loc["python"]
    check("training python", Path(py).exists(), py)
    if Path(py).exists():
        r = subprocess.run([py, "-c", "import sys, importlib.metadata as m, mlagents, mlagents_envs, torch, setuptools, psutil, psycopg, pyarrow, yaml;"
                                      "print(sys.version.split()[0], m.version('mlagents'), torch.__version__, setuptools.__version__, pyarrow.__version__)"],
                           capture_output=True, text=True)
        good = r.returncode == 0
        check("python packages (mlagents, torch, psycopg, pyarrow, psutil)", good, r.stdout.strip() if good else r.stderr.strip()[-200:])
        if good:
            st = r.stdout.split()[3]
            check("setuptools < 81 (spike friction #2)", int(st.split(".")[0]) < 81, st)
    clone = Path(loc["mlagents_clone"])
    check("ml-agents clone (Unity package source)", (clone / "com.unity.ml-agents" / "package.json").exists(), str(clone))
    b = fingerprint.latest_build()
    check("training build", b is not None, b["build_dir"] if b else "Tools ▸ RL ▸ Build Training Player")
    if b:
        errs = launcher.preflight(b)
        check("trainer config agrees with the build (gamma, clock, behaviour)", not errs, "; ".join(errs))
        has_canary = (Path(b["build_dir"]) / "canary.json").exists()
        check("canary result for this build", has_canary, "" if has_canary else "run `rl canary` (or `train` runs it)")
        from rl.supervisor import demo_dir_for
        d = demo_dir_for(b["fingerprint"])
        check("demonstrations for behaviour cloning (optional)", True, str(d) if d else "none yet — `rl record-demos`")
        if d:
            good, detail = _demo_alignment(d)
            check("demo labels aligned with their observations (rl/demo_fix.py)", good, detail)
    from rl import db
    check("database", db.available(), "127.0.0.1:" + db.env()["RL_DB_PORT"] if db.available() else "`rl db up` (Docker Desktop must be running)")
    from rl import backup
    bd = backup.backup_dir()
    check("backup folder (backup_dir in config/local.json)", bd.parent.exists(),
          str(bd) if bd.parent.exists() else f"{bd} — is Google Drive for desktop running?")
    return 0 if ok else 1


def cmd_verify_env(a) -> int:
    """Open the build through mlagents_envs (no trainer, no learning): check the behaviour spec, take random steps."""
    build = _need_build()
    code = f"""
import numpy as np
from mlagents_envs.environment import UnityEnvironment
from mlagents_envs.side_channel.engine_configuration_channel import EngineConfigurationChannel
eng = EngineConfigurationChannel()
env = UnityEnvironment(file_name=r"{Path(build['build_dir']) / paths.EXE_NAME}", no_graphics=True, base_port=5205, timeout_wait=180,
                       side_channels=[eng], additional_args=["--rl-mode", "selfplay", "--rl-log-root", r"{paths.STATE / 'verify_env'}"])
eng.set_configuration_parameters(time_scale=1.0, capture_frame_rate=30)
env.reset()
names = list(env.behavior_specs.keys())
print("behaviours:", names)
spec = env.behavior_specs[names[0]]
print("observations:", [(o.name, o.shape) for o in spec.observation_specs])
print("actions: discrete branches", spec.action_spec.discrete_branches)
agents = 0
for i in range({a.steps}):
    for name in names:
        dec, term = env.get_steps(name)
        agents = max(agents, len(dec))
        if len(dec) > 0:
            env.set_actions(name, spec.action_spec.random_action(len(dec)))
    env.step()
print("steps taken:", {a.steps}, "max agents in one decision:", agents)
env.close()
"""
    r = subprocess.run([procs.python_exe(), "-c", code], cwd=str(paths.TRAINING))
    return r.returncode


def cmd_tensorboard(a) -> int:
    py = Path(procs.python_exe())
    _out(f'"{py.parent / "tensorboard.exe"}" --logdir "{paths.RESULTS}"')
    _out("Then open http://localhost:6006 (Elo is only meaningful after a few hundred thousand steps — spike friction #13;"
         " `rl evaluate` gives the absolute curve).")
    return 0


# ============================================================================ main

def main(argv: list[str] | None = None) -> int:
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass
    ap = argparse.ArgumentParser(prog="rl", description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)

    t = sub.add_parser("train")
    t.add_argument("--hours", type=float, required=True)
    t.add_argument("--envs", type=int, default=0)
    t.add_argument("--fresh", action="store_true", help="new run from random weights")
    t.add_argument("--label", help="short tag for a NEW run (goes into backup file names), e.g. fresh-bc-fog")
    t.add_argument("--note", help="why a NEW run exists / what changed (stored in run.json and runs/LINEAGE.md)")
    t.add_argument("--bc", action="store_true",
                   help="behaviour cloning from this build's recorded demos in THIS session, even for an initialised "
                        "or resumed run (pulls the policy towards the scripted commander on purpose)")
    t.add_argument("--bc-strength", type=float, default=None,
                   help="behaviour-cloning strength (constant). Default: the strength of the run's last cloning "
                        "session, else 0.5. Lower = a weaker pull towards the teacher, room to surpass it.")
    t.add_argument("--from-checkpoint", metavar="RUN@STEP",
                   help="start a NEW run initialised from that exact checkpoint, found in results/ or in the backups "
                        "(e.g. commander_009@432922). Combine with --bc to keep cloning from its first session.")
    t.add_argument("--no-bc", action="store_true",
                   help="no behaviour cloning this session — a run that started by cloning otherwise keeps a "
                        "constant pull towards the demos on every resume")
    t.add_argument("--yes", action="store_true", help="accept the new-run confirmation")
    t.add_argument("--widen", type=int, metavar="N",
                   help="with --from-checkpoint: widen that checkpoint to N hidden units without losing what it learned "
                        "(function-preserving, verified); the new run trains at N. The source checkpoint is untouched.")
    t.add_argument("--skip-canary", action="store_true")
    t.add_argument("--canary-matches", type=int, default=8)
    t.add_argument("--base-port", type=int, default=5005)
    t.set_defaults(fn=cmd_train)

    sub.add_parser("status").set_defaults(fn=cmd_status)
    nt = sub.add_parser("note", help="add a journal entry to a run (what changed / what was observed)")
    nt.add_argument("text", nargs="+")
    nt.add_argument("--run")
    nt.set_defaults(fn=cmd_note)
    sub.add_parser("stop").set_defaults(fn=cmd_stop)
    sub.add_parser("diff").set_defaults(fn=cmd_diff)

    e = sub.add_parser("evaluate")
    e.add_argument("--matches", type=int, default=60, help="60: 20 matches swing ±~20 points (decision 07.10)")
    e.add_argument("--run")
    e.add_argument("--layout", choices=["authored", "random"], default="authored")
    e.add_argument("--note", help="context for this evaluation (stored with its result)")
    e.add_argument("--stage", type=int, help="curriculum stage to evaluate at (0 = short/small/one zone); default: full game")
    e.add_argument("--style", choices=["rush", "bait", "raider"], default="rush",
                   help="scripted opponent style; rush is the fixed reference (the skill curve), others are tagged in the id")
    e.set_defaults(fn=cmd_evaluate)

    r = sub.add_parser("record-demos")
    r.add_argument("--matches", type=int, default=40)
    r.add_argument("--procs", type=int, default=4)
    r.add_argument("--keep-old", action="store_true", help="keep earlier demos of this build in the cloning set")
    r.set_defaults(fn=cmd_record_demos)

    du = sub.add_parser("duel", help="scripted style vs scripted style — validate a teacher")
    du.add_argument("--red", choices=["rush", "bait", "raider"], default="bait")
    du.add_argument("--blue", choices=["rush", "bait", "raider"], default="rush")
    du.add_argument("--matches", type=int, default=100)
    du.add_argument("--procs", type=int, default=4)
    du.add_argument("--stage", type=int, help="curriculum stage settings to play at; default: full game")
    du.add_argument("--red-buy", choices=["balanced", "artillery"], default="balanced",
                    help="red's purchases: the scripted balanced mix, or artillery only (balance experiment)")
    du.add_argument("--blue-buy", choices=["balanced", "artillery"], default="balanced",
                    help="blue's purchases: the scripted balanced mix, or artillery only (balance experiment)")
    du.set_defaults(fn=cmd_duel)

    c = sub.add_parser("canary")
    c.add_argument("--matches", type=int, default=8)
    c.set_defaults(fn=cmd_canary)

    sub.add_parser("ingest").set_defaults(fn=cmd_ingest)
    sub.add_parser("report").set_defaults(fn=cmd_report)
    sub.add_parser("backup").set_defaults(fn=cmd_backup)
    rs = sub.add_parser("restore")
    rs.add_argument("zip", nargs="?", help="backup zip (default: the newest in backup_dir)")
    rs.add_argument("--force", action="store_true", help="overwrite existing runs / checkpoints / database")
    rs.set_defaults(fn=cmd_restore)
    d = sub.add_parser("db")
    d.add_argument("action", choices=["up", "down", "migrate", "status"])
    d.set_defaults(fn=cmd_db)
    sub.add_parser("doctor").set_defaults(fn=cmd_doctor)
    v = sub.add_parser("verify-env")
    v.add_argument("--steps", type=int, default=20)
    v.set_defaults(fn=cmd_verify_env)
    sub.add_parser("tensorboard").set_defaults(fn=cmd_tensorboard)

    a = ap.parse_args(argv)
    return a.fn(a)
