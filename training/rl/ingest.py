"""Move what the players wrote into long-term storage (RL-DESIGN §4.1, §5, §10.4).

    logs/matches/*.ndjson          → Postgres (match, participants, events, snapshots, outcome)
    logs/trajectories/*.traj.gz    → Parquet under data/trajectories/rules=…/obs=…/date=…/

CRASH SAFETY:
  • a file still named *.tmp is a match in progress — skipped; if it has not grown for STALE_MINUTES it
    belonged to a killed process and is ingested as ABORTED (tagged, kept, excluded by the views);
  • a truncated last line (process killed mid-write) is ignored, never fatal;
  • one transaction per match, INSERT … ON CONFLICT DO NOTHING on the match id, and the file is moved to
    ingested/ only after commit — so re-running after a crash never duplicates anything.
"""
from __future__ import annotations

import gzip
import json
import shutil
import struct
import time
from datetime import datetime, timedelta, timezone
from pathlib import Path

from rl import paths

STALE_MINUTES = 30


# ============================================================================ matches → Postgres

def ingest_matches(conn, log=print) -> dict:
    src = paths.MATCH_LOGS
    done_dir, bad_dir = src / "ingested", src / "rejected"
    done_dir.mkdir(parents=True, exist_ok=True)
    stats = {"ingested": 0, "duplicates": 0, "aborted": 0, "rejected": 0, "stale_tmp": 0}

    # Stale .tmp files: the writer died. Rename so the match is ingested as aborted.
    for tmp in src.glob("*.ndjson.tmp"):
        if time.time() - tmp.stat().st_mtime > STALE_MINUTES * 60:
            tmp.replace(tmp.with_name(tmp.name.replace(".ndjson.tmp", ".aborted.ndjson")))
            stats["stale_tmp"] += 1

    for f in sorted(src.glob("*.ndjson")):
        aborted_file = f.name.endswith(".aborted.ndjson")
        try:
            result = _ingest_one(conn, f, aborted_file)
        except Exception as e:  # a single bad file must not stop the rest
            bad_dir.mkdir(parents=True, exist_ok=True)
            shutil.move(str(f), bad_dir / f.name)
            log(f"  rejected {f.name}: {e}")
            stats["rejected"] += 1
            continue
        stats[result] += 1
        if result == "ingested" and aborted_file:
            stats["aborted"] += 1
        shutil.move(str(f), done_dir / f.name)
    _refresh_views(conn)
    return stats


def _read_events(path: Path) -> list[dict]:
    events = []
    with open(path, encoding="utf-8") as fh:
        for line in fh:
            line = line.strip()
            if not line:
                continue
            try:
                events.append(json.loads(line))
            except json.JSONDecodeError:
                break  # truncated last line of a killed writer — everything before it is valid
    return events


def _ingest_one(conn, path: Path, aborted_file: bool) -> str:
    events = _read_events(path)
    start = next((e for e in events if e.get("e") == "match_start"), None)
    if start is None:
        raise ValueError("no match_start")
    end = next((e for e in reversed(events) if e.get("e") == "match_end"), None)
    p = start["p"]
    match_id = start["m"]
    status = "complete" if (end is not None and not end["p"].get("aborted") and not aborted_file) else "aborted"
    tps = int(p.get("ticks_per_second") or 30)
    started = datetime.fromtimestamp(path.stat().st_ctime, tz=timezone.utc)
    last_tick = events[-1].get("t", 0) if events else 0

    with conn.transaction():
        cur = conn.execute(
            "INSERT INTO match (id, run_id, mode, status, rules_hash, sim_hash, obs_hash, map_hash, seed, layout, "
            "started_at, ended_at, tick_count, ticks_per_second, source_file) "
            "VALUES (%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s) ON CONFLICT (id) DO NOTHING",
            (match_id, p.get("run_id") or None, p.get("mode"), status, p.get("rules_hash"), p.get("sim_hash"),
             p.get("obs_hash"), p.get("map_hash"), p.get("seed"), json.dumps(p.get("layout")),
             started, started + timedelta(seconds=last_tick / tps), last_tick, tps, path.name))
        if cur.rowcount == 0:
            return "duplicates"

        conn.execute("INSERT INTO map (map_hash, map_id) VALUES (%s,%s) ON CONFLICT DO NOTHING",
                     (p.get("map_hash"), p.get("map_id")))

        controllers = p.get("controllers", {})
        loadouts = p.get("loadouts", {})
        for team in ("red", "blue"):
            conn.execute("INSERT INTO match_participant (match_id, team, controller, loadout) VALUES (%s,%s,%s,%s)",
                         (match_id, team, controllers.get(team, "unknown"), json.dumps(loadouts.get(team))))

        with conn.cursor().copy("COPY match_event (match_id, seq, tick, team, event_type, schema_version, payload) FROM STDIN") as cp:
            for seq, e in enumerate(events):
                cp.write_row((match_id, seq, e.get("t", 0), e.get("team"), e.get("e"), e.get("v", 1), json.dumps(e.get("p", {}))))

        for e in events:
            if e.get("e") == "snapshot":
                conn.execute("INSERT INTO match_snapshot (match_id, tick, state) VALUES (%s,%s,%s) ON CONFLICT DO NOTHING",
                             (match_id, e.get("t", 0), json.dumps(e.get("p", {}))))

        if end is not None:
            ep = end["p"]
            conn.execute("INSERT INTO match_outcome (match_id, winner, reason, tiebreak, is_draw, final_state) VALUES (%s,%s,%s,%s,%s,%s)",
                         (match_id, ep.get("winner"), ep.get("reason"), ep.get("tiebreak"), bool(ep.get("is_draw")), json.dumps(ep)))
        else:
            conn.execute("INSERT INTO match_outcome (match_id, winner, reason, tiebreak, is_draw, final_state) VALUES (%s,NULL,'Aborted',NULL,false,NULL)",
                         (match_id,))
    return "ingested"


def _refresh_views(conn) -> None:
    for view in ("mv_outcomes", "mv_eval_vs_scripted"):
        try:
            conn.execute(f"REFRESH MATERIALIZED VIEW {view}")
        except Exception:
            conn.rollback()


# ============================================================================ training curves → Postgres

def ingest_training_metrics(conn, log=print) -> dict:
    """Copy every TensorBoard scalar under results/ into training_metric (004_training_metrics.sql).

    ML-Agents writes losses, entropy, reward, Elo and the runner's Match/* stats only to event files; this puts them
    in the database next to the matches. Idempotent: rows upsert on (run, tag, step) and a file that has not grown
    since its last copy is skipped. A file being written by a running trainer is read as far as it goes and picked up
    again once it grows.
    """
    try:
        from tensorboard.backend.event_processing.event_accumulator import EventAccumulator
    except ImportError:
        log("[ingest] tensorboard not installed — training curves not copied")
        return {"files": 0, "points": 0}

    from rl import runs

    seen = {r[0]: r[1] for r in conn.execute("SELECT path, size_bytes FROM training_metric_file")}
    files = points = 0
    for f in sorted(paths.RESULTS.glob("*/*/events.out.tfevents.*")):
        rel = f.relative_to(paths.RESULTS).as_posix()
        size = f.stat().st_size
        if seen.get(rel) == size:
            continue
        run_id = f.parts[-3]
        kind = "eval" if "-eval-" in run_id else "train"
        parent = run_id.split("-eval-")[0]
        try:
            offset = runs.step_offset(runs.load(parent))
        except Exception:
            offset = None   # no run.json (very early runs): global_step stays NULL

        ea = EventAccumulator(str(f), size_guidance={"scalars": 0})
        ea.Reload()
        rows = []
        for tag in ea.Tags().get("scalars", []):
            for s in ea.Scalars(tag):
                rows.append((run_id, kind, parent, tag, s.step, None if offset is None else offset + s.step,
                             datetime.fromtimestamp(s.wall_time, tz=timezone.utc), float(s.value)))
        with conn.transaction():
            with conn.cursor() as cur:
                cur.executemany(
                    "INSERT INTO training_metric (run_id, kind, parent_run, tag, step, global_step, wall_time, value) "
                    "VALUES (%s,%s,%s,%s,%s,%s,%s,%s) ON CONFLICT (run_id, tag, step) DO UPDATE SET "
                    "value=EXCLUDED.value, wall_time=EXCLUDED.wall_time, global_step=EXCLUDED.global_step", rows)
            conn.execute("INSERT INTO training_metric_file (path, size_bytes) VALUES (%s,%s) ON CONFLICT (path) "
                         "DO UPDATE SET size_bytes=EXCLUDED.size_bytes, ingested_at=now()", (rel, size))
        files += 1
        points += len(rows)
    return {"files": files, "points": points}


# ============================================================================ trajectories → Parquet

def read_trajectory(path: Path) -> dict:
    """Parse one .traj.gz (format: Assets/Scripts/RL/Telemetry/TrajectoryWriter.cs). Tolerates a cut-off tail."""
    import numpy as np

    raw = bytearray()
    with gzip.open(path, "rb") as fh:
        try:
            while chunk := fh.read(1 << 20):
                raw += chunk
        except (EOFError, OSError):
            pass  # truncated gzip — keep what decoded
    data = bytes(raw)
    if data[:4] != b"RLTJ":
        raise ValueError("not a trajectory file")
    version, hlen = struct.unpack_from("<ii", data, 4)
    header = json.loads(data[12:12 + hlen].decode("utf-8"))
    V, AF, ZF = header["vector_size"], header["army_features"], header["zone_features"]
    off = 12 + hlen
    dec, rew, end = [], [], None
    try:
        while off < len(data):
            kind = data[off]; off += 1
            if kind == 1:
                tick, army = struct.unpack_from("<ii", data, off); off += 8
                team, scripted = data[off], data[off + 1]; off += 2
                na, nz = struct.unpack_from("<hh", data, off); off += 4
                vec = np.frombuffer(data, "<f4", V, off); off += 4 * V
                arm = np.frombuffer(data, "<f4", na * AF, off); off += 4 * na * AF
                zon = np.frombuffer(data, "<f4", nz * ZF, off); off += 4 * nz * ZF
                acts = struct.unpack_from("<4i", data, off); off += 16
                dec.append((tick, army, team, scripted, na, nz, vec, arm, zon, acts))
            elif kind == 2:
                tick, r = struct.unpack_from("<if", data, off); off += 8
                rew.append((tick, r))
            elif kind == 3:
                tick = struct.unpack_from("<i", data, off)[0]
                outcome = data[off + 4]
                terminal = struct.unpack_from("<f", data, off + 5)[0]
                off += 9
                end = (tick, outcome, terminal)
            else:
                break
    except struct.error:
        pass  # truncated record at the tail
    return {"header": header, "decisions": dec, "rewards": rew, "end": end, "version": version}


def ingest_trajectories(log=print) -> dict:
    import pyarrow as pa
    import pyarrow.parquet as pq

    src = paths.TRAJ_LOGS
    done_dir = src / "ingested"
    done_dir.mkdir(parents=True, exist_ok=True)
    stats = {"files": 0, "decisions": 0, "rejected": 0}
    for f in sorted(src.glob("*.traj.gz")):
        try:
            t = read_trajectory(f)
        except Exception as e:
            log(f"  rejected {f.name}: {e}")
            stats["rejected"] += 1
            continue
        h = t["header"]
        match_id = h["match_id"]
        day = datetime.fromtimestamp(f.stat().st_mtime, tz=timezone.utc).strftime("%Y-%m-%d")
        out = paths.DATA / "trajectories" / f"rules={h['rules_hash'][:12]}" / f"obs={h['obs_hash'][:12]}" / f"date={day}"
        out.mkdir(parents=True, exist_ok=True)
        aborted = ".aborted." in f.name or (t["end"] is not None and t["end"][1] == 3)

        d = t["decisions"]
        decisions = pa.table({
            "match_id": [match_id] * len(d),
            "tick": [x[0] for x in d],
            "army_id": [x[1] for x in d],
            "team": [("red", "blue")[x[2]] for x in d],
            "scripted": [bool(x[3]) for x in d],
            "n_armies": [x[4] for x in d],
            "n_zones": [x[5] for x in d],
            "vector": [x[6].tolist() for x in d],
            "armies": [x[7].tolist() for x in d],
            "zones": [x[8].tolist() for x in d],
            "action_type": [x[9][0] for x in d],
            "target_cell": [x[9][1] for x in d],
            "formation": [x[9][2] for x in d],
            "purchase": [x[9][3] for x in d],
            "aborted": [aborted] * len(d),
        })
        rewards = pa.table({
            "match_id": [match_id] * len(t["rewards"]),
            "tick": [r[0] for r in t["rewards"]],
            "reward_red": [r[1] for r in t["rewards"]],
        })
        # Written as .tmp and renamed: a Parquet file is unreadable until its footer is written (§10.4).
        for name, table in (("decisions", decisions), ("rewards", rewards)):
            final = out / f"{match_id}.{name}.parquet"
            tmp = final.with_suffix(".parquet.tmp")
            pq.write_table(table, tmp, compression="zstd")
            tmp.replace(final)
        stats["files"] += 1
        stats["decisions"] += len(d)
        shutil.move(str(f), done_dir / f.name)
    return stats
