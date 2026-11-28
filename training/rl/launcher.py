"""Decide what "train for N hours" means right now, and start it (RL-DESIGN §10.5).

The decision table (§10.5.3):

    situation found                                  action                                    asks?
    no runs yet                                      first run (BC from demos when they exist) no
    run exists, sim/rules/obs identical              --resume                                  no
      … and only the level changed (newer build)     --resume on the newer build               no
    sim_hash or rules_hash changed                   show diff → new run --initialize-from     YES
    obs_hash changed, same shape                     new run --initialize-from                 YES
    obs_hash changed, shape changed                  new run from scratch                      YES
    previous session crashed                         resume from last checkpoint, report loss  no
    --fresh                                          new run from scratch                      no (explicit)

"New run" never means "from scratch" unless asked or the network can no longer load (§10.5.3).
"""
from __future__ import annotations

import json
import subprocess
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path

import yaml

from rl import fingerprint, paths, procs, runs


@dataclass
class Plan:
    action: str                       # first | resume | new_run | fresh
    mode: str                         # resume | initialize | fresh  (supervisor --mode)
    run: dict | None = None           # the run to train (created lazily for new runs)
    previous: dict | None = None
    build: dict | None = None
    init_from: str | None = None
    needs_confirmation: bool = False
    init_checkpoint: dict | None = None   # branch from a SPECIFIC checkpoint (runs.find_checkpoint)
    lines: list[str] = field(default_factory=list)


# ============================================================================ preflight

def preflight(build: dict) -> list[str]:
    """Errors that make training pointless. Warnings are printed by the caller."""
    errors: list[str] = []
    fp = build["fingerprint"]
    cfg = yaml.safe_load(paths.TRAIN_CONFIG.read_text(encoding="utf-8"))

    if fp.get("behavior_name") and fp["behavior_name"] not in cfg.get("behaviors", {}):
        errors.append(f"trainer config has no behaviour '{fp['behavior_name']}' (RLTrainingSettings.behaviorName)")
    beh = cfg.get("behaviors", {}).get(paths.BEHAVIOR, {})
    gamma = beh.get("reward_signals", {}).get("extrinsic", {}).get("gamma")
    if fp.get("gamma") is not None and gamma is not None and abs(float(gamma) - float(fp["gamma"])) > 1e-6:
        errors.append(f"gamma mismatch: YAML {gamma} vs Unity {fp['gamma']} — reward shaping is only policy-invariant with equal gamma (§7)")
    eng = cfg.get("engine_settings", {})
    if fp.get("ticks_per_second") and int(eng.get("capture_frame_rate", -1)) != int(fp["ticks_per_second"]):
        errors.append(f"engine_settings.capture_frame_rate {eng.get('capture_frame_rate')} != ticksPerSecond {fp['ticks_per_second']}")
    if float(eng.get("time_scale", 1)) != 1.0:
        errors.append("engine_settings.time_scale must be 1 (speed comes from unthrottled fixed-step frames)")

    py = paths.local()["python"]
    if not Path(py).exists():
        errors.append(f"training python not found: {py} (config/local.json)")
    else:
        r = subprocess.run([py, "-c", "import mlagents, setuptools, torch; print(setuptools.__version__, torch.__version__)"],
                           capture_output=True, text=True)
        if r.returncode != 0:
            errors.append("mlagents is not importable in the training venv: " + r.stderr.strip()[-300:])
        else:
            st = r.stdout.split()[0]
            if int(st.split(".")[0]) >= 81:
                errors.append(f"setuptools {st} breaks mlagents (pkg_resources removed) — pip install \"setuptools<81\" (spike friction #2)")
    return errors


# ============================================================================ crash detection

def previous_session_crashed() -> tuple[bool, str]:
    """status.json says running/starting/stopping, but the supervisor process is gone."""
    if not paths.STATUS_FILE.exists():
        return False, ""
    st = json.loads(paths.STATUS_FILE.read_text(encoding="utf-8"))
    if st.get("state") in ("running", "starting", "stopping") and not procs.pid_alive(st.get("pid")):
        run_id = st.get("run_id")
        ck = runs.latest_checkpoint(run_id) if run_id else None
        lost = ""
        if ck is not None and st.get("updated_at"):
            last = datetime.fromtimestamp(ck.stat().st_mtime, tz=timezone.utc)
            upd = datetime.fromisoformat(st["updated_at"])
            lost = f" ~{max(0, int((upd - last).total_seconds() // 60))} min of training since the last checkpoint was lost."
        return True, f"The previous session of {run_id} (session {st.get('session_no')}) crashed.{lost}"
    return False, ""


def mark_crashed_session() -> None:
    st = json.loads(paths.STATUS_FILE.read_text(encoding="utf-8"))
    run_id = st.get("run_id")
    if run_id and (runs.run_dir(run_id) / "run.json").exists():
        run = runs.load(run_id)
        if run["sessions"] and not run["sessions"][-1].get("stop_reason"):
            run["sessions"][-1].update(stop_reason="crash", ended_at=st.get("updated_at"), step_end=runs.last_step(run_id))
            runs.save(run)
            from rl import db
            db.write_session(dict(run_id=run_id, session_no=run["sessions"][-1]["no"], started_at=run["sessions"][-1]["started_at"],
                                  ended_at=st.get("updated_at"), step_start=run["sessions"][-1].get("step_start"),
                                  step_end=runs.last_step(run_id), stop_reason="crash",
                                  sim_hash=run["fingerprint"]["sim_hash"], rules_hash=run["fingerprint"]["rules_hash"]))
    st["state"] = "crashed"
    paths.STATUS_FILE.write_text(json.dumps(st, indent=2), encoding="utf-8")


def supervisor_running() -> dict | None:
    if not paths.STATUS_FILE.exists():
        return None
    st = json.loads(paths.STATUS_FILE.read_text(encoding="utf-8"))
    return st if st.get("state") in ("running", "starting", "stopping") and procs.pid_alive(st.get("pid")) else None


# ============================================================================ the decision

def decide(build: dict, fresh: bool) -> Plan:
    new_fp = build["fingerprint"]
    cur_id = runs.current_id()
    cur = runs.load(cur_id) if cur_id and (runs.run_dir(cur_id) / "run.json").exists() else None

    if fresh:
        return Plan("fresh", "fresh", previous=cur, build=build,
                    lines=["Explicit --fresh: a new run with random weights (nothing is initialised from earlier runs)."])

    if cur is None:
        return Plan("first", "fresh", build=build, lines=["No training runs yet — starting the first run."])

    old_fp = fingerprint.build_fingerprint(cur["build_dir"]) if (Path(cur["build_dir"]) / "fingerprint.json").exists() else cur["fingerprint"]
    v = fingerprint.compare(old_fp, new_fp)

    if v.identical:
        plan = Plan("resume", "resume" if runs.has_checkpoint(cur["run_id"]) else ("initialize" if cur.get("initialized_from") else "fresh"),
                    run=cur, build=build, init_from=cur.get("initialized_from"))
        if Path(cur["build_dir"]).resolve() != Path(build["build_dir"]).resolve():
            plan.lines.append("Same game (code, rules, observations); only the level changed — resuming on the newer build (maps are variety, §8.6).")
            cur["build_dir"] = build["build_dir"]
            runs.save(cur)
        return plan

    header = f"Game changed since run \"{cur['run_id']}\" (sim {'changed' if v.sim_changed else 'same'}, " \
             f"rules {'changed' if v.rules_changed else 'same'}, observations {'changed' if v.obs_changed else 'same'}):"
    if v.can_initialize_from and runs.has_checkpoint(cur["run_id"]):
        tail = f"Start a new run initialised from {cur['run_id']}? Nothing learned is lost; the change is recorded."
        return Plan("new_run", "initialize", previous=cur, build=build, init_from=cur["run_id"], needs_confirmation=True,
                    lines=[header, *v.lines, tail])
    tail = ("The observation SHAPE changed, so the old network cannot be loaded — this new run starts from scratch."
            if not v.can_initialize_from else f"{cur['run_id']} has no checkpoint yet, so the new run starts from scratch.")
    return Plan("new_run", "fresh", previous=cur, build=build, needs_confirmation=True, lines=[header, *v.lines, tail])


def decide_from_checkpoint(build: dict, spec: str) -> Plan:
    """`train --from-checkpoint RUN@STEP`: a NEW run initialised from that exact checkpoint (local or from a backup).
    Refused if the network cannot load on this build (observation/action shape changed, §9.8)."""
    try:
        parent_id, step_s = spec.split("@")
        step = int(step_s.replace(",", "").replace("_", ""))
    except ValueError:
        raise SystemExit(f"--from-checkpoint wants RUN@STEP, e.g. commander_009@432922 (got {spec!r}).")
    if not (runs.run_dir(parent_id) / "run.json").exists():
        raise SystemExit(f"No run {parent_id}.")
    parent = runs.load(parent_id)
    old_fp = (fingerprint.build_fingerprint(parent["build_dir"])
              if (Path(parent["build_dir"]) / "fingerprint.json").exists() else parent["fingerprint"])
    v = fingerprint.compare(old_fp, build["fingerprint"])
    if not v.can_initialize_from:
        raise SystemExit(f"{parent_id}'s network cannot load on this build: the observation/action SHAPE changed.")
    path, elo, source = runs.find_checkpoint(parent_id, step)
    lines = [f"New run initialised from {parent_id} at step {step:,} ({source})"
             + (f", Elo {elo:.0f}" if elo else "") + "."]
    if not v.identical:
        lines += ["The game changed since that run:", *v.lines]
    return Plan("new_run", "initialize", previous=parent, build=build, init_from=parent_id,
                init_checkpoint={"path": str(path), "step": step, "elo": elo, "source": source}, lines=lines)


def materialize(plan: Plan, notes: str = "", label: str = "", network: dict | None = None) -> dict:
    """Create the run a plan refers to (new/first/fresh) and return it. notes/label describe a NEW run only."""
    if plan.run is not None:
        return plan.run
    run = runs.create(plan.build, initialized_from=plan.init_from, from_scratch=plan.mode == "fresh",
                      notes=notes, label=label, init_checkpoint=plan.init_checkpoint, network=network)
    plan.run = run
    return run


def start_supervisor(run: dict, plan: Plan, hours: float, envs: int, base_port: int, bc: bool = False,
                     no_bc: bool = False, bc_strength: float | None = None) -> int:
    args = [procs.python_exe(), "-m", "rl.supervisor", "--run-id", run["run_id"], "--hours", str(hours),
            "--envs", str(envs), "--mode", plan.mode, "--base-port", str(base_port)]
    if bc:
        args += ["--bc"]
    if no_bc:
        args += ["--no-bc"]
    if bc_strength is not None:
        args += ["--bc-strength", str(bc_strength)]
    if plan.mode == "initialize" and plan.init_from:
        args += ["--init-from", plan.init_from]
    env = dict(**__import__("os").environ)
    env["PYTHONPATH"] = str(paths.TRAINING)
    env["PYTHONUNBUFFERED"] = "1"
    log = paths.STATE / f"supervisor_{run['run_id']}.log"
    return procs.spawn_detached(args, log, paths.TRAINING, env)


# ============================================================================ canary (§9.7)

CANARY_TOLERANCE = 0.35   # relative change that counts as drift — an open question until variance is measured (§12)


def canary_summary(path: Path) -> dict:
    c = json.loads(path.read_text(encoding="utf-8"))
    ms = c.get("matches", [])
    n = max(1, len(ms))
    return {
        "matches": len(ms),
        "mean_seconds": sum(m["seconds"] for m in ms) / n,
        "red_win": sum(m["winner"] == "red" for m in ms) / n,
        "blue_win": sum(m["winner"] == "blue" for m in ms) / n,
        "draw": sum(m["winner"] == "draw" for m in ms) / n,
        "mean_deaths": sum(m["deaths_red"] + m["deaths_blue"] for m in ms) / n,
        "mean_damage": sum(m["damage_red"] + m["damage_blue"] for m in ms) / n,
        "mean_zone_flips": sum(m["zone_flips"] for m in ms) / n,
    }


def canary_drift(new: dict, old: dict) -> list[str]:
    out = []
    for k in ("mean_seconds", "mean_deaths", "mean_damage", "mean_zone_flips"):
        a, b = old.get(k, 0), new.get(k, 0)
        base = max(abs(a), 1e-6)
        if abs(b - a) / base > CANARY_TOLERANCE:
            out.append(f"{k}: {a:.1f} → {b:.1f} ({(b - a) / base:+.0%})")
    return out


def previous_canary(build_dir: Path) -> Path | None:
    cands = [p / "canary.json" for p in paths.BUILDS.iterdir() if p.is_dir() and p.resolve() != build_dir.resolve() and (p / "canary.json").exists()]
    return max(cands, key=lambda p: p.stat().st_mtime) if cands else None
