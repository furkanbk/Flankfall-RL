"""The detached session supervisor — one training session from start to graceful end (RL-DESIGN §10.5).

Started by `rl train` as a DETACHED process, so the session survives the terminal or Claude session that
launched it. It:
  1. kills orphaned players / trainer processes on the session's ports;
  2. writes the resolved trainer config for this session into the run folder;
  3. starts mlagents-learn (via rl.mlagents_entry) with --resume / --initialize-from / fresh;
  4. while it runs: keeps the machine awake, measures steps/minute, warns if checkpoints would be more than
     ~15 minutes apart (§10.8), copies pool snapshots into Training/pool (≥ every 1M steps), updates
     state/status.json;
  5. at the deadline or on `rl stop`: requests a GRACEFUL stop (final checkpoint + ONNX export);
  6. afterwards: final pool snapshot, session row (DB, or spooled), log ingest, off-machine backup
     (rl.backup → backup_dir in local.json), status "stopped".

Everything it knows is in state/status.json, which `rl status` reads.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import threading
import time
from datetime import datetime, timedelta, timezone
from pathlib import Path

import yaml

from rl import db, fingerprint, paths, procs, runs

STEP_RE = re.compile(r"Step: (\d+)\. Time Elapsed: ([\d.]+) s")
# mlagents writes Elo to training_status.json only when a session ends; the summary line has the live value.
ELO_RE = re.compile(r"ELO: (\d+(?:\.\d+)?)")   # the line ends "ELO: 1550.674." — keep the full stop out
POOL_EVERY_STEPS = 1_000_000
CHECKPOINT_WARN_MINUTES = 15
# Behaviour cloning (runs/DECISIONS.md 2026-09-28): a CONSTANT pull toward the scripted teacher for every session
# that clones (steps 0 = mlagents' constant schedule). With the old linear anneal to 0 over 150k steps,
# commander_007 drifted from 46% MOVE to 86% HOLD as the pull faded, and stopped walking to the zone.
BC_STRENGTH = 0.5
BC_ANNEAL_STEPS = 0


class Status:
    """state/status.json writer. A failed write must never take the session down: on Windows the atomic
    replace is refused (WinError 5) while any other process has the file open — `rl status`, an antivirus
    scan, the search indexer. Session 2 of commander_001 died that way, orphaning a trainer that then hung
    on its unread stdout pipe. So: retry briefly, then skip this write (the next one catches up)."""

    def __init__(self, **kw):
        self.d = kw
        self.d.setdefault("warnings", [])
        self._write_failed = False

    def set(self, **kw):
        self.d.update(kw)
        self.d["updated_at"] = runs.now_iso()
        try:
            paths.STATE.mkdir(parents=True, exist_ok=True)
            tmp = paths.STATUS_FILE.with_suffix(".tmp")
            tmp.write_text(json.dumps(self.d, indent=2), encoding="utf-8")
            for attempt in range(10):
                try:
                    tmp.replace(paths.STATUS_FILE)
                    self._write_failed = False
                    return
                except PermissionError:
                    time.sleep(0.1 * (attempt + 1))
            raise PermissionError(f"{paths.STATUS_FILE} stayed locked")
        except OSError as e:
            if not self._write_failed:
                print(f"[rl] status.json not updated ({e}); will retry on the next update", flush=True)
            self._write_failed = True

    def warn(self, msg: str):
        if msg not in self.d["warnings"]:
            self.d["warnings"].append(msg)
            print("[rl] WARNING " + msg, flush=True)
        self.set()


def resolved_config(run: dict, envs: int, base_port: int, use_bc: bool, bc_strength: float = BC_STRENGTH,
                    init_checkpoint: str | None = None) -> tuple[Path, dict]:
    cfg = yaml.safe_load(paths.TRAIN_CONFIG.read_text(encoding="utf-8"))
    cfg.setdefault("env_settings", {})
    cfg["env_settings"]["num_envs"] = envs
    cfg["env_settings"]["base_port"] = base_port
    beh = cfg["behaviors"][paths.BEHAVIOR]
    # The run's own network width (a widened run, or a descendant of one). A config width that differs from the
    # checkpoint's would NOT fail: mlagents loads with strict=False and silently reinitialises the network.
    beh.setdefault("network_settings", {})["hidden_units"] = runs.hidden_units(run)
    demo_dir = demo_dir_for(run["fingerprint"])
    if use_bc and demo_dir is not None:
        beh["behavioral_cloning"] = {"demo_path": str(demo_dir).replace("\\", "/"),
                                     "strength": bc_strength, "steps": BC_ANNEAL_STEPS}
    if init_checkpoint:
        # An explicit file: mlagents' TorchModelSaver loads trainer_settings.init_path as is (no --initialize-from,
        # which could only take a run's LATEST checkpoint). First session only — on a resume init_path would win
        # over the run's own checkpoint.
        beh["init_path"] = str(init_checkpoint)
    apply_lineage(run, cfg)
    session_no = len(run["sessions"]) + 1
    out = runs.run_dir(run["run_id"]) / f"session_{session_no:03d}.yaml"
    out.write_text(yaml.safe_dump(cfg, sort_keys=False), encoding="utf-8")
    return out, cfg


def apply_lineage(run: dict, cfg: dict) -> None:
    """Continue an initialised run where its parent left off (runs.inherit_lineage).

    Curriculum: lessons advance on PROGRESS = run step / max_steps, and a new run starts at step 0. Each
    progress threshold is shifted down by the inherited steps, so every lesson still begins at the same
    GLOBAL step it would have in the parent. A lesson the lineage has ALREADY PASSED (shifted threshold 0)
    also gets min_lesson_length 0, so it ends at once: keeping the authored 100-episode minimum replayed
    every beginner lesson for ~100 matches at the start of each new run — a whole 20-minute session of
    120 s / small-army / one-zone games (measured 27.09, commander_003). Lessons are kept, not deleted,
    because mlagents restores the lesson INDEX on --resume. Elo: self-play starts from the parent's rating.
    """
    lineage = run.get("lineage") or {}
    offset = runs.step_offset(run)
    beh = cfg["behaviors"][paths.BEHAVIOR]
    if offset:
        max_steps = float(beh["max_steps"])
        for param in (cfg.get("environment_parameters") or {}).values():
            for lesson in (param.get("curriculum") or []) if isinstance(param, dict) else []:
                crit = lesson.get("completion_criteria")
                if crit and crit.get("measure") == "progress":
                    crit["threshold"] = round(max(0.0, float(crit["threshold"]) - offset / max_steps), 6)
                    if crit["threshold"] <= 0.0:
                        crit["min_lesson_length"] = 0   # already passed by the lineage: skip it immediately
    if lineage.get("elo_start") and "self_play" in beh:
        beh["self_play"]["initial_elo"] = round(float(lineage["elo_start"]), 1)


def demo_dir_for(fp: dict) -> Path | None:
    """Demonstrations recorded with THIS game and THIS observation layout (never mix versions, §6 rule 5)."""
    d = paths.DEMO_LOGS / f"{fingerprint.short(fp['rules_hash'])}_{fingerprint.short(fp['obs_hash'])}"
    return d if d.exists() and any(d.glob("*.demo")) else None


def pool_snapshot(run: dict, status: Status, last_pool_step: int, force: bool = False) -> int:
    """Copy the newest exported ONNX into the permanent pool when enough steps have passed."""
    src_dir = runs.results_dir(run["run_id"]) / paths.BEHAVIOR
    onnx = sorted(src_dir.glob(f"{paths.BEHAVIOR}-*.onnx"), key=lambda p: int(re.findall(r"-(\d+)\.onnx$", p.name)[0])) if src_dir.exists() else []
    if not onnx:
        return last_pool_step
    newest = onnx[-1]
    step = int(re.findall(r"-(\d+)\.onnx$", newest.name)[0])
    if step <= last_pool_step or (not force and step - last_pool_step < POOL_EVERY_STEPS):
        return last_pool_step
    dst_dir = paths.POOL / run["run_id"]
    dst_dir.mkdir(parents=True, exist_ok=True)
    dst = dst_dir / newest.name
    shutil.copy2(newest, dst)
    try:
        db.add_agent_version(run["run_id"], step, str(dst), run["fingerprint"]["obs_hash"], runs.elo(run["run_id"]))
    except Exception as e:
        status.warn(f"pool snapshot saved but not recorded in DB ({e.__class__.__name__}); `rl ingest` will not backfill it")
    print(f"[rl] pool snapshot: {dst}", flush=True)
    return step


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--run-id", required=True)
    ap.add_argument("--hours", type=float, required=True)
    ap.add_argument("--envs", type=int, required=True)
    ap.add_argument("--mode", choices=["resume", "initialize", "fresh"], required=True)
    ap.add_argument("--init-from")
    ap.add_argument("--base-port", type=int, default=5005)
    ap.add_argument("--bc", action="store_true", help="behaviour cloning this session (explicit request)")
    ap.add_argument("--no-bc", action="store_true", help="no behaviour cloning this session, even for a run that clones")
    ap.add_argument("--bc-strength", type=float, default=None, help="constant behaviour-cloning strength this session")
    a = ap.parse_args()

    run = runs.load(a.run_id)
    session_no = len(run["sessions"]) + 1
    started = datetime.now(timezone.utc)
    deadline = started + timedelta(hours=a.hours)
    status = Status(state="starting", run_id=a.run_id, session_no=session_no, pid=os.getpid(), elo=None, global_steps=None,
                    started_at=started.isoformat(timespec="seconds"), deadline=deadline.isoformat(timespec="seconds"),
                    hours=a.hours, envs=a.envs, mode=a.mode, init_from=a.init_from, steps=None, steps_per_min=None)
    status.set()
    if paths.STOP_FILE.exists():
        paths.STOP_FILE.unlink()

    killed = procs.kill_orphans(range(a.base_port, a.base_port + a.envs + 2))
    for k in killed:
        print("[rl] killed orphan " + k, flush=True)

    # Behaviour cloning bootstraps RANDOM weights by default. An initialised run already carries a trained policy,
    # and cloning the scripted demos pulls it back towards the scripted commander — which is sometimes exactly the
    # point (27.09: a policy that forgot how to take zones under fog), so `train --bc` asks for it explicitly.
    # A run that STARTED by cloning keeps cloning when resumed (constant pull, DECISIONS.md 28.09): dropping it at a
    # session boundary would let the policy drift back to HOLD exactly as the old anneal did. `--no-bc` ends it.
    first_session_from_scratch = a.mode == "fresh" and not run["sessions"]
    keep_cloning = a.mode == "resume" and bool(run["sessions"]) and bool(run["sessions"][0].get("bc"))
    use_bc = (first_session_from_scratch or keep_cloning or a.bc) and not a.no_bc
    # Strength: explicit flag, else the run's last cloning session (so a plain `train` keeps a chosen weaker pull),
    # else the default.
    last_bc = [s.get("bc_strength") for s in run["sessions"] if s.get("bc") and s.get("bc_strength") is not None]
    bc_strength = a.bc_strength if a.bc_strength is not None else (last_bc[-1] if last_bc else BC_STRENGTH)
    # Branching from a specific checkpoint (train --from-checkpoint): only the run's FIRST session loads it.
    init_ckpt = (run.get("lineage") or {}).get("init_checkpoint") if a.mode == "initialize" and not run["sessions"] else None
    cfg_path, cfg = resolved_config(run, a.envs, a.base_port, use_bc=use_bc, bc_strength=bc_strength,
                                    init_checkpoint=init_ckpt)
    ckpt_interval = int(cfg["behaviors"][paths.BEHAVIOR].get("checkpoint_interval", 500000))

    step_start = runs.last_step(a.run_id)
    session_row = dict(run_id=a.run_id, session_no=session_no, started_at=started.isoformat(), ended_at=None,
                       step_start=step_start, step_end=None, stop_reason=None,
                       sim_hash=run["fingerprint"]["sim_hash"], rules_hash=run["fingerprint"]["rules_hash"])
    try:
        db.upsert_run(run, cfg)
    except Exception:
        pass
    db.write_session(session_row)
    run["sessions"].append({"no": session_no, "started_at": session_row["started_at"], "mode": a.mode,
                            "bc": bool(use_bc and demo_dir_for(run["fingerprint"]) is not None),
                            "bc_strength": bc_strength if use_bc else None,
                            "config": cfg_path.name, "step_start": step_start})
    runs.save(run)

    exe = str(Path(run["build_dir"]) / paths.EXE_NAME)
    args = [procs.python_exe(), "-m", "rl.mlagents_entry", str(cfg_path),
            "--run-id", a.run_id, "--results-dir", str(paths.RESULTS), "--env", exe,
            "--num-envs", str(a.envs), "--base-port", str(a.base_port), "--no-graphics",
            "--timeout-wait", "180", "--max-lifetime-restarts", "0", "--torch-device", "cpu"]
    if a.mode == "resume":
        args.append("--resume")
    else:
        if a.mode == "initialize" and a.init_from and not init_ckpt:   # a specific checkpoint rides in init_path
            args += ["--initialize-from", a.init_from]
        # A new run whose first session died before its first checkpoint left a results folder behind;
        # mlagents refuses to start over it without --force (there is nothing in it worth keeping).
        if runs.results_dir(a.run_id).exists() and not runs.has_checkpoint(a.run_id):
            args.append("--force")
    args += ["--env-args", "--rl-mode", "selfplay", "--rl-log-root", str(paths.LOGS), "--rl-run-id", a.run_id]

    env = os.environ.copy()
    env["RL_STOP_FILE"] = str(paths.STOP_FILE)
    env["PYTHONUNBUFFERED"] = "1"
    env["PYTHONPATH"] = str(paths.TRAINING) + os.pathsep + env.get("PYTHONPATH", "")
    session_log = runs.run_dir(a.run_id) / f"session_{session_no:03d}.log"
    print("[rl] " + " ".join(args), flush=True)

    stop_reason = "crash"
    last_pool_step = max([int(m) for m in re.findall(r"-(\d+)\.onnx", " ".join(p.name for p in (paths.POOL / a.run_id).glob("*.onnx")))] or [0])
    with procs.keep_awake() as awake, open(session_log, "a", encoding="utf-8") as logf:
        if not awake:
            status.warn("could not request keep-awake; make sure the machine does not sleep during the session")
        child = subprocess.Popen(args, cwd=str(paths.TRAINING), env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                 text=True, encoding="utf-8", errors="replace", creationflags=0x08000000)
        status.set(state="running", child_pid=child.pid)

        samples: list[tuple[float, int]] = []

        def reader():
            for line in child.stdout:
                logf.write(line)
                logf.flush()
                try:
                    parse(line)
                except Exception as ex:   # a parsing bug must never stop draining the trainer's pipe (it would block)
                    print(f"[rl] could not parse trainer line ({ex!r}): {line.strip()[:200]}", flush=True)

        def parse(line: str):
                m = STEP_RE.search(line)
                if m:
                    step, secs = int(m.group(1)), float(m.group(2))
                    samples.append((time.time(), step))
                    status.set(steps=step, global_steps=runs.global_step(run, step))
                    e = ELO_RE.search(line)
                    if e:
                        status.set(elo=float(e.group(1)))
                if "Exported" in line or "Saved Model" in line:
                    status.set(last_checkpoint_at=runs.now_iso())

        t = threading.Thread(target=reader, daemon=True)
        t.start()

        stop_requested_by = None
        next_pool_check = time.time() + 60
        while child.poll() is None:
            time.sleep(5)
            now = datetime.now(timezone.utc)
            if stop_requested_by is None:
                if now >= deadline:
                    stop_requested_by = "timer"
                    paths.STOP_FILE.write_text("timer", encoding="utf-8")
                    status.set(state="stopping", stop_requested_by="timer")
                elif paths.STOP_FILE.exists():
                    stop_requested_by = "user"
                    status.set(state="stopping", stop_requested_by="user")
            # steps/minute from the trainer's own summaries (first ones excluded: startup is slow)
            if len(samples) >= 3:
                (t0, s0), (t1, s1) = samples[1], samples[-1]
                if t1 > t0 and s1 > s0:
                    spm = (s1 - s0) / ((t1 - t0) / 60.0)
                    status.set(steps_per_min=round(spm))
                    minutes = ckpt_interval / spm
                    if minutes > CHECKPOINT_WARN_MINUTES:
                        status.warn(f"checkpoint_interval {ckpt_interval} ≈ {minutes:.0f} min between checkpoints at "
                                    f"{spm:.0f} steps/min — lower it to ~{int(spm * 12):,} in config/commander.yaml")
            if time.time() >= next_pool_check:
                last_pool_step = pool_snapshot(run, status, last_pool_step)
                next_pool_check = time.time() + 60
        t.join(timeout=10)

        rc = child.returncode
        if stop_requested_by and rc == 0:
            stop_reason = "graceful" if stop_requested_by == "user" else "timeout"
        elif stop_requested_by:
            stop_reason = "graceful" if stop_requested_by == "user" else "timeout"
            status.warn(f"trainer exited with code {rc} while stopping — check {session_log.name}")
        else:
            stop_reason = "crash"
            status.warn(f"trainer exited unexpectedly (code {rc}) — see {session_log}")

    last_pool_step = pool_snapshot(run, status, last_pool_step, force=True)
    step_end = runs.last_step(a.run_id)
    ended = datetime.now(timezone.utc)
    session_row.update(ended_at=ended.isoformat(), step_end=step_end, stop_reason=stop_reason)
    db.write_session(session_row)
    run = runs.load(a.run_id)
    run["sessions"][-1].update(ended_at=session_row["ended_at"], step_end=step_end, stop_reason=stop_reason)
    runs.save(run)

    ingest_note = ""
    try:
        from rl import ingest
        conn = db.connect()
        conn.autocommit = True
        s = ingest.ingest_matches(conn, log=lambda m: print(m, flush=True))
        ingest_note = f"ingested {s['ingested']} matches"
        try:   # the session's learning curves (TensorBoard → training_metric); never blocks the match ingest
            mt = ingest.ingest_training_metrics(conn, log=lambda m: print(m, flush=True))
            ingest_note += f", {mt['points']:,} curve points"
        except Exception as e:
            ingest_note += f" (curves not copied: {e.__class__.__name__}; run `rl ingest`)"
        try:   # rebuild the thesis page (report/flankfall_thesis.html) so it includes this session
            from rl import report
            report.build(conn)
            ingest_note += ", report rebuilt"
        except Exception as e:
            ingest_note += f" (report not rebuilt: {e.__class__.__name__}; run `rl report`)"
        conn.close()
    except Exception as e:
        ingest_note = f"logs not ingested ({e.__class__.__name__}); run `rl ingest` later"
    # Off-machine backup (Google Drive folder from local.json) — after ingest, so the DB dump has this session.
    try:
        from rl import backup
        bpath = backup.create(reason=f"after session {session_no} ({stop_reason})", log=lambda m: print(m, flush=True))
        backup_note = f"backed up → {bpath}"
    except Exception as e:
        backup_note = f"backup FAILED ({e.__class__.__name__}: {e}); run `rl backup`"
        status.warn(backup_note)
    if paths.STOP_FILE.exists():
        paths.STOP_FILE.unlink()
    status.set(state="stopped", stop_reason=stop_reason, ended_at=session_row["ended_at"], steps=step_end,
               global_steps=runs.global_step(run, step_end), elo=runs.elo(a.run_id), ingest=ingest_note, backup=backup_note)
    print(f"[rl] session {session_no} {stop_reason}: steps {step_start} → {step_end}; {ingest_note}; {backup_note}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
