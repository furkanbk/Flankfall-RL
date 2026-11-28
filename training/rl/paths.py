"""Where everything lives. One module, so no other file hard-codes a path.

Layout under Training/ (see README.md):
    config/     trainer YAMLs + local.json (machine paths)        — checked in (local.json is not)
    builds/     immutable training players, one per fingerprint   — ignored
    runs/       one folder per training run: run.json + resolved configs
    results/    mlagents --results-dir (checkpoints, TensorBoard)
    pool/       permanent ONNX snapshots (the model lineage)
    logs/       what the players write: matches/, trajectories/, demos/, canary/
    data/       Parquet produced by the ingester
    state/      supervisor status, stop requests, supervisor logs, session spool
"""
from __future__ import annotations

import json
from pathlib import Path

TRAINING = Path(__file__).resolve().parents[1]
PROJECT = TRAINING.parent

CONFIG = TRAINING / "config"
BUILDS = TRAINING / "builds"
RUNS = TRAINING / "runs"
RESULTS = TRAINING / "results"
POOL = TRAINING / "pool"
LOGS = TRAINING / "logs"
DATA = TRAINING / "data"
STATE = TRAINING / "state"
SQL = TRAINING / "sql"
DB_DIR = TRAINING / "db"

MATCH_LOGS = LOGS / "matches"
TRAJ_LOGS = LOGS / "trajectories"
DEMO_LOGS = LOGS / "demos"

TRAIN_CONFIG = CONFIG / "commander.yaml"
EVAL_CONFIG = CONFIG / "commander_eval.yaml"

STATUS_FILE = STATE / "status.json"
STOP_FILE = STATE / "stop.request"
SESSION_SPOOL = STATE / "sessions.jsonl"      # session rows written while the DB was unreachable

BEHAVIOR = "Commander"
EXE_NAME = "StrategyRL.exe"

_LOCAL_DEFAULTS = {
    # The spike's environment (MLAGENTS-SPIKE-RESULT): Python 3.10.12, mlagents 1.2.0.dev0, torch 2.2.2+cpu.
    "python": "python",
    "mlagents_clone": "../ml-agents",
    "default_envs": 4,
}


def local() -> dict:
    """Machine-specific settings from config/local.json, falling back to the spike's defaults."""
    cfg = dict(_LOCAL_DEFAULTS)
    p = CONFIG / "local.json"
    if p.exists():
        cfg.update(json.loads(p.read_text(encoding="utf-8")))
    return cfg


def ensure_dirs() -> None:
    for d in (BUILDS, RUNS, RESULTS, POOL, LOGS, MATCH_LOGS, TRAJ_LOGS, DEMO_LOGS, DATA, STATE):
        d.mkdir(parents=True, exist_ok=True)
