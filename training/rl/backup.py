"""Off-machine backups of everything training has learned, and one-command restore.

WHAT. One zip per backup, written to `backup_dir` from config/local.json (a Google Drive for desktop folder,
so the Drive client uploads it; nothing here talks to Google). The supervisor writes one after every
session; `rl backup` writes one on demand; the newest `backup_keep` (default 10) are kept.

WHAT IS IN IT — only what cannot be regenerated:
    results/   mlagents checkpoints (.pt, checkpoint.pt), ONNX exports, TensorBoard events   (the learning)
    pool/      permanent ONNX snapshots — self-play opponents and model lineage
    runs/      run.json (fingerprints, session history) + per-session resolved configs and logs
    config/    trainer YAMLs and local.json
    data/      Parquet trajectories (ingested; the raw files are not kept forever)
    db/strategy_rl.dump   pg_dump -Fc of the telemetry database (matches, outcomes, Elo, agent versions)
    state/sessions.jsonl  session rows spooled while the DB was down (if any)
    manifest.json         what, when, which run/step, and what was skipped

WHAT IS NOT: builds/ (1.7 GB, rebuilt from the same code in Unity → same fingerprint), logs/demos
(re-recordable with `rl record-demos`), raw logs/matches + logs/trajectories (already in the DB / Parquet),
Unity player logs, db/.env (a local password; a restored database gets a fresh one).

WHY STAGE LOCALLY. The zip is built under state/ and only then copied to Drive as `<name>.partial` and
renamed, so the Drive client never uploads a half-written file and a failed copy leaves no fake backup.
"""
from __future__ import annotations

import json
import os
import shutil
import subprocess
import zipfile
from datetime import datetime
from pathlib import Path
from typing import Callable

from rl import paths, runs

CONTAINER = "strategy-rl-postgres"          # db/docker-compose.yml container_name
DUMP_NAME = "db/strategy_rl.dump"
PREFIX = "rl-backup-"
INCLUDED_DIRS = ("results", "pool", "runs", "config", "data", "checkpoints_keep", "report")


def backup_dir() -> Path:
    d = paths.local().get("backup_dir")
    return Path(d) if d else paths.TRAINING / "backups"


def _keep() -> int:
    return max(1, int(paths.local().get("backup_keep", 10)))


def _skip(rel: str) -> bool:
    name = rel.rsplit("/", 1)[-1]
    return "__pycache__" in rel or (name.startswith("Player-") and name.endswith(".log"))


def _pg_dump(out: Path) -> str | None:
    """pg_dump -Fc (already compressed) via the DB container. Returns None on success, else the reason."""
    from rl import db
    e = db.env()
    try:
        with open(out, "wb") as f:
            r = subprocess.run(["docker", "exec", CONTAINER, "pg_dump", "-U", e["RL_DB_USER"], "-d", e["RL_DB_NAME"], "-Fc"],
                               stdout=f, stderr=subprocess.PIPE, timeout=600)
    except (OSError, subprocess.TimeoutExpired) as ex:
        return f"{ex.__class__.__name__}: {ex}"
    if r.returncode != 0:
        return r.stderr.decode(errors="replace").strip()[-300:] or f"pg_dump exit {r.returncode}"
    return None


def create(reason: str = "manual", log: Callable[[str], None] = print) -> Path:
    """Write one backup zip to backup_dir() and prune old ones. Raises only if nothing could be written."""
    dest_dir = backup_dir()
    dest_dir.mkdir(parents=True, exist_ok=True)

    run_id = runs.current_id()
    step = None
    if run_id:
        # newest checkpoint FILE, not training_status.json — a hard-killed trainer leaves the latter stale
        ck = runs.latest_checkpoint(run_id)
        step = max(runs.last_step(run_id), int(ck.stem.rsplit("-", 1)[1]) if ck else 0)
    stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
    label = ""
    if run_id:
        try:
            label = runs.load(run_id).get("label") or ""
        except Exception:
            label = ""
    # e.g. rl-backup-20260928-013000-commander_005-fresh-bc-fog-step93583.zip — the label says WHAT the run is.
    name = f"{PREFIX}{stamp}" + (f"-{run_id}" + (f"-{label}" if label else "") + f"-step{step}"
                                 if run_id and step is not None else "") + ".zip"

    paths.STATE.mkdir(parents=True, exist_ok=True)
    stage = paths.STATE / "backup.stage.zip"
    dump = paths.STATE / "backup.stage.dump"
    skipped: list[str] = []

    db_error = _pg_dump(dump)
    if db_error:
        skipped.append(f"database ({db_error})")
        log(f"[rl] backup: database not included — {db_error}")

    files = 0
    with zipfile.ZipFile(stage, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for top in INCLUDED_DIRS:
            root = paths.TRAINING / top
            if not root.exists():
                continue
            for p in sorted(root.rglob("*")):
                if not p.is_file():
                    continue
                rel = p.relative_to(paths.TRAINING).as_posix()
                if _skip(rel):
                    continue
                try:
                    z.write(p, rel)
                    files += 1
                except OSError as ex:          # a file being rewritten right now: note it, keep going
                    skipped.append(f"{rel} ({ex.__class__.__name__})")
        if paths.SESSION_SPOOL.exists():
            z.write(paths.SESSION_SPOOL, paths.SESSION_SPOOL.relative_to(paths.TRAINING).as_posix())
        if not db_error:
            z.write(dump, DUMP_NAME, compress_type=zipfile.ZIP_STORED)
        z.writestr("manifest.json", json.dumps({
            "created_at": datetime.now().astimezone().isoformat(timespec="seconds"),
            "reason": reason, "run_id": run_id, "step": step, "elo": runs.elo(run_id) if run_id else None,
            "files": files, "database": not db_error, "skipped": skipped,
            "not_included": ["builds/", "logs/demos/", "logs/matches/", "logs/trajectories/", "db/.env", "Unity player logs"],
        }, indent=2))
    dump.unlink(missing_ok=True)

    partial = dest_dir / (name + ".partial")
    shutil.copyfile(stage, partial)
    os.replace(partial, dest_dir / name)
    size_mb = stage.stat().st_size / 1e6
    stage.unlink(missing_ok=True)

    pruned = prune(dest_dir, _keep())
    log(f"[rl] backup: {dest_dir / name} ({size_mb:.1f} MB, {files} files"
        + (", database" if not db_error else ", NO database") + (f"; pruned {len(pruned)} old" if pruned else "") + ")")
    return dest_dir / name


def prune(dest_dir: Path, keep: int) -> list[Path]:
    """Delete all but the newest `keep` backups (names are timestamped, so name order is age order)."""
    backups = sorted(p for p in dest_dir.glob(f"{PREFIX}*.zip"))
    old = backups[:-keep] if len(backups) > keep else []
    for p in old:
        p.unlink(missing_ok=True)
    for p in dest_dir.glob(f"{PREFIX}*.zip.partial"):     # leftovers of an interrupted copy
        p.unlink(missing_ok=True)
    return old


def latest() -> Path | None:
    d = backup_dir()
    found = sorted(d.glob(f"{PREFIX}*.zip")) if d.exists() else []
    return found[-1] if found else None


# ---------------------------------------------------------------------------------------------- restore

def existing_state() -> list[str]:
    """What a restore would overwrite on this machine (empty = safe to restore without --force)."""
    found = []
    if any(runs.run_dir(r).joinpath("run.json").exists() for r in (p.name for p in paths.RUNS.glob("*") if p.is_dir())):
        found.append("runs/ (training runs)")
    if any(paths.RESULTS.rglob("*.pt")):
        found.append("results/ (checkpoints)")
    try:
        from rl import db
        with db.connect() as c:
            n = c.execute("SELECT count(*) FROM match").fetchone()[0]
        if n:
            found.append(f"database ({n} matches)")
    except Exception:
        pass
    return found


def restore(zip_path: Path, log: Callable[[str], None] = print) -> None:
    """Unpack a backup into Training/ and load its database dump. Caller checks existing_state() first."""
    with zipfile.ZipFile(zip_path) as z:
        manifest = json.loads(z.read("manifest.json"))
        members = [m for m in z.namelist() if m not in ("manifest.json", DUMP_NAME)]
        local_json = "config/local.json"
        if local_json in members and (paths.CONFIG / "local.json").exists():
            members.remove(local_json)                  # this machine's paths win over the backed-up ones
        z.extractall(paths.TRAINING, members=members)
        log(f"Restored {len(members)} files from {zip_path.name} (run {manifest.get('run_id')}, step {manifest.get('step')}).")

        if DUMP_NAME not in z.namelist():
            log("This backup has no database dump; the database was left as it is.")
            return
        from rl import db
        if not db.available():
            db.up()
        e = db.env()
        dump = paths.STATE / "restore.dump"               # subprocess stdin needs a real file, not a zip stream
        paths.STATE.mkdir(parents=True, exist_ok=True)
        with z.open(DUMP_NAME) as src, open(dump, "wb") as dst:
            shutil.copyfileobj(src, dst)
    try:
        with open(dump, "rb") as src:
            r = subprocess.run(["docker", "exec", "-i", CONTAINER, "pg_restore", "--clean", "--if-exists", "--no-owner",
                                "-U", e["RL_DB_USER"], "-d", e["RL_DB_NAME"]],
                               stdin=src, capture_output=True, timeout=1800)
    finally:
        dump.unlink(missing_ok=True)
    errors = [l for l in r.stderr.decode(errors="replace").splitlines() if "error" in l.lower()]
    if r.returncode != 0 and errors:
        raise RuntimeError("pg_restore failed:\n" + "\n".join(errors[-10:]))
    log("Database restored.")
