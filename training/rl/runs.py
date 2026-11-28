"""Training runs (RL-DESIGN §10.5.3 vocabulary).

A RUN is one continuous learning curve on one version of the game — it lives as long as the game's
rules/code/observation layout do not change. A SESSION is one sitting at the machine; a run is made of
many sessions. Runs/<run_id>/run.json holds the run's identity, its pinned build and every session.
"""
from __future__ import annotations

import json
import re
from datetime import datetime, timezone
from pathlib import Path

from rl import paths


def now_iso() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="seconds")


def run_dir(run_id: str) -> Path:
    return paths.RUNS / run_id


def load(run_id: str) -> dict:
    return json.loads((run_dir(run_id) / "run.json").read_text(encoding="utf-8"))


def save(run: dict) -> None:
    d = run_dir(run["run_id"])
    d.mkdir(parents=True, exist_ok=True)
    tmp = d / "run.json.tmp"
    tmp.write_text(json.dumps(run, indent=2), encoding="utf-8")
    tmp.replace(d / "run.json")
    # Keep the human-readable history (runs/LINEAGE.md, inside every backup) in step with run.json.
    from rl import lineage
    lineage.write()


def current_id() -> str | None:
    p = paths.RUNS / "current.txt"
    return p.read_text(encoding="utf-8").strip() if p.exists() else None


def set_current(run_id: str) -> None:
    paths.RUNS.mkdir(parents=True, exist_ok=True)
    (paths.RUNS / "current.txt").write_text(run_id, encoding="utf-8")


def all_ids() -> list[str]:
    if not paths.RUNS.exists():
        return []
    return sorted(p.name for p in paths.RUNS.iterdir() if (p / "run.json").exists())


def next_id(prefix: str = "commander") -> str:
    nums = [int(m.group(1)) for r in all_ids() if (m := re.fullmatch(rf"{prefix}_(\d+)", r))]
    return f"{prefix}_{(max(nums) + 1 if nums else 1):03d}"


def sanitize_label(label: str | None) -> str:
    """A short tag safe for file names: lower-case letters, digits and dashes (it goes into backup zip names)."""
    s = re.sub(r"[^a-z0-9]+", "-", (label or "").lower()).strip("-")
    return s[:40]


def default_hidden_units() -> int:
    """hidden_units in config/commander.yaml — the width of every run that does not record its own."""
    import yaml
    cfg = yaml.safe_load(paths.TRAIN_CONFIG.read_text(encoding="utf-8"))
    return int(cfg["behaviors"][paths.BEHAVIOR]["network_settings"]["hidden_units"])


def hidden_units(run: dict) -> int:
    """The network width this run's checkpoints have. A run records it only when it differs from the config
    default (it was widened, or descends from a widened run); everything else is the config's width."""
    return int((run.get("network") or {}).get("hidden_units") or default_hidden_units())


def create(build: dict, initialized_from: str | None, from_scratch: bool, notes: str = "", label: str = "",
           init_checkpoint: dict | None = None, network: dict | None = None) -> dict:
    """init_checkpoint: {"path", "step", "elo", "source"} to branch from a SPECIFIC earlier checkpoint of
    `initialized_from` instead of its latest one (the path is copied into the run folder, which is backed up)."""
    fp = build["fingerprint"]
    run = {
        "run_id": next_id(),
        "created_at": now_iso(),
        "initialized_from": initialized_from,
        "from_scratch": from_scratch,
        "build_dir": build["build_dir"],
        "fingerprint": {k: fp.get(k) for k in ("sim_hash", "rules_hash", "obs_hash", "obs_shape")},
        "sessions": [],
        "notes": notes,
        "label": sanitize_label(label),
        "journal": [],
        "evaluations": [],
    }
    if initialized_from:
        run["lineage"] = inherit_lineage(initialized_from)
        parent_net = load(initialized_from).get("network")
        if parent_net and parent_net.get("hidden_units"):      # a child of a widened run has the parent's width
            run["network"] = {"hidden_units": int(parent_net["hidden_units"]), "inherited_from": initialized_from}
    if network:                                                # a widening sets the width explicitly
        run["network"] = network
    if init_checkpoint:
        import shutil
        dst = run_dir(run["run_id"]) / f"init_{initialized_from}-{init_checkpoint['step']}.pt"
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(init_checkpoint["path"], dst)
        parent = load(initialized_from)
        run["lineage"].update(parent_step=int(init_checkpoint["step"]),
                              step_offset=step_offset(parent) + int(init_checkpoint["step"]),
                              elo_start=init_checkpoint.get("elo"),
                              init_checkpoint=str(dst), init_source=init_checkpoint.get("source"))
    save(run)
    set_current(run["run_id"])
    return run


# ---------------------------------------------------------------- lineage
#
# --initialize-from carries only the network WEIGHTS: mlagents starts the new run at step 0, Elo at
# initial_elo and the curriculum at lesson 0. The policy, though, is the same one that already trained
# for the parent's steps. The lineage block records that history once, at creation, so that:
#   * status and reports can show the GLOBAL step count (what the policy has actually trained for);
#   * the curriculum keeps following global steps (supervisor.resolved_config shifts the thresholds);
#   * Elo continues from the parent's final rating instead of restarting at 1200.

def inherit_lineage(parent_id: str) -> dict:
    parent = load(parent_id)
    parent_offset = step_offset(parent)
    parent_step = last_step(parent_id)
    return {
        "parent": parent_id,
        "parent_step": parent_step,
        "step_offset": parent_offset + parent_step,
        "elo_start": elo(parent_id),
    }


def add_note(run_id: str, text: str) -> dict:
    """Append a timestamped entry to a run's journal (what changed, why, what was observed)."""
    run = load(run_id)
    run.setdefault("journal", []).append({"at": now_iso(), "text": text.strip()})
    save(run)
    return run


def add_evaluation(run_id: str, record: dict) -> dict:
    """Store one evaluation result on the run it evaluated (W/L/D, step, layout, eval id)."""
    run = load(run_id)
    run.setdefault("evaluations", []).append({"at": now_iso(), **record})
    save(run)
    return run


def step_offset(run: dict) -> int:
    """Steps the policy trained for in ancestor runs (0 for a run from scratch)."""
    return int((run.get("lineage") or {}).get("step_offset", 0))


def global_step(run: dict, step: int | None = None) -> int:
    return step_offset(run) + (last_step(run["run_id"]) if step is None else step)


def chain(run: dict) -> list[dict]:
    """The run and its ancestors, oldest first (commander_001 → … → run)."""
    out = [run]
    while out[0].get("initialized_from") and (run_dir(out[0]["initialized_from"]) / "run.json").exists():
        out.insert(0, load(out[0]["initialized_from"]))
    return out


def results_dir(run_id: str) -> Path:
    return paths.RESULTS / run_id


def has_checkpoint(run_id: str) -> bool:
    d = results_dir(run_id) / paths.BEHAVIOR
    return d.exists() and any(d.glob("*.pt"))


def latest_checkpoint(run_id: str) -> Path | None:
    d = results_dir(run_id) / paths.BEHAVIOR
    pts = sorted(d.glob(f"{paths.BEHAVIOR}-*.pt"), key=lambda p: p.stat().st_mtime) if d.exists() else []
    return pts[-1] if pts else None


def training_status(run_id: str) -> dict:
    """mlagents' own run_logs/training_status.json (steps, checkpoints, Elo)."""
    p = results_dir(run_id) / "run_logs" / "training_status.json"
    try:
        return json.loads(p.read_text(encoding="utf-8")) if p.exists() else {}
    except (OSError, json.JSONDecodeError):
        return {}


def last_step(run_id: str) -> int:
    st = training_status(run_id).get(paths.BEHAVIOR, {})
    cps = st.get("checkpoints", [])
    return int(cps[-1]["steps"]) if cps else 0


def elo(run_id: str) -> float | None:
    st = training_status(run_id).get(paths.BEHAVIOR, {})
    v = st.get("elo") or st.get("ELO")
    return float(v) if v is not None else None


# ---------------------------------------------------------------- a specific earlier checkpoint
#
# mlagents' --initialize-from only takes a run's LATEST checkpoint, and keep_checkpoints (5) deletes older rolling
# ones after ~100k steps. To branch from an earlier point (28.09: commander_009 was best at step 432,922, before a
# session without behaviour cloning made it worse), the .pt is found locally or in the off-machine backups.

def find_checkpoint(run_id: str, step: int) -> tuple[Path, float | None, str]:
    """Locate <run_id>'s full training checkpoint at <step>. Returns (path to a local .pt, Elo at that point if known,
    where it came from). Looks in results/ first, then in the backup zips (newest first) and extracts it."""
    import zipfile
    name = f"{paths.BEHAVIOR}-{step}.pt"
    local = results_dir(run_id) / paths.BEHAVIOR / name
    if local.exists():
        st_elo = elo(run_id) if last_step(run_id) == step else None
        return local, st_elo, str(local)

    from rl import backup
    member = f"results/{run_id}/{paths.BEHAVIOR}/{name}"
    status_member = f"results/{run_id}/run_logs/training_status.json"
    d = backup.backup_dir()
    for z in sorted(d.glob(f"{backup.PREFIX}*.zip"), reverse=True) if d.exists() else []:
        with zipfile.ZipFile(z) as zf:
            if member not in zf.namelist():
                continue
            out = paths.STATE / "init_checkpoints" / f"{run_id}-{step}.pt"
            out.parent.mkdir(parents=True, exist_ok=True)
            out.write_bytes(zf.read(member))
            st_elo = None
            if status_member in zf.namelist():
                st = json.loads(zf.read(status_member)).get(paths.BEHAVIOR, {})
                cps = st.get("checkpoints", [])
                if cps and int(cps[-1]["steps"]) == step:
                    v = st.get("elo") or st.get("ELO")
                    st_elo = float(v) if v is not None else None
            return out, st_elo, z.name
    raise FileNotFoundError(f"No checkpoint {name} of {run_id} in results/ or in the backups ({d}).")
