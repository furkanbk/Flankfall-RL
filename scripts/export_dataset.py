"""Export the Flankfall RL telemetry database (and the Parquet trajectory store) to a public dataset.

What it does
------------
* Reads every table of the training telemetry database (Postgres, schema in training/sql/) and writes
  one zstd-compressed Parquet file (or a set of numbered shards for the big tables) per table.
  JSONB columns are written as JSON strings so the files load in any Parquet reader.
* Small tables (runs, sessions, models, matches, outcomes, participants, learning curves) go to
  ``--small-out`` (the GitHub repo's data/tables/).
* Everything, including the large event / snapshot tables, goes to ``--full-out`` (the Hugging Face
  dataset folder). ``--traj-src`` (Training/data/trajectories) is consolidated into large shards there.
* Local machine paths (build folders, checkpoint locations, backup drive) are rewritten to
  repository-relative placeholders so nothing about the original machine leaks.

Usage
-----
    python scripts/export_dataset.py --dsn "host=127.0.0.1 port=5433 dbname=strategy_rl user=rl password=..." \
        --small-out data/tables --full-out ../Flankfall-RL-dataset --traj-src <Training>/data/trajectories
"""
from __future__ import annotations

import argparse
import json
import re
import time
import uuid
from pathlib import Path

import pyarrow as pa
import pyarrow.dataset as ds
import pyarrow.parquet as pq

# Tables small enough for git (rows < ~100k, a few MB compressed).
SMALL = ["ruleset", "map", "training_run", "training_session", "agent_version", "match",
         "match_participant", "match_outcome", "training_metric", "training_metric_file"]
# Large append-only telemetry: sharded, Hugging Face only.
LARGE = {"match_event": ("match_id, seq", 3_000_000), "match_snapshot": ("match_id, tick", 1_000_000)}
# Materialised views worth shipping as convenience summaries.
VIEWS = ["mv_outcomes", "mv_eval_vs_scripted"]

_PATH_RULES = [
    (re.compile(r"[A-Za-z]:[/\\]+Users[/\\]+[^/\\]+[/\\]+Unity[/\\]+strategy-game[/\\]+Training[/\\]+", re.I), "Training/"),
    (re.compile(r"[A-Za-z]:[/\\]+Users[/\\]+[^/\\]+[/\\]+", re.I), "~/"),
    (re.compile(r"[A-Za-z]:[/\\]+My Drive[/\\]+[^\"']*", re.I), "<backup_dir>"),
]


def scrub(v):
    if isinstance(v, str):
        for rx, rep in _PATH_RULES:
            v = rx.sub(rep, v)
        return v
    return v


def to_arrow(cols, rows, json_cols, do_scrub):
    data = {}
    for i, c in enumerate(cols):
        vals = [r[i] for r in rows]
        if c in json_cols:
            vals = [None if x is None else json.dumps(x, separators=(",", ":"), ensure_ascii=False) for x in vals]
        elif vals and any(isinstance(x, (bytes, memoryview)) for x in vals if x is not None):
            vals = [None if x is None else bytes(x) for x in vals]
        if do_scrub:
            vals = [scrub(x) for x in vals]
        vals = [str(x) if isinstance(x, uuid.UUID) else x for x in vals]
        data[c] = vals
    return pa.table(data)


def json_columns(conn, table):
    q = ("SELECT a.attname FROM pg_attribute a JOIN pg_class c ON c.oid=a.attrelid "
         "WHERE c.relname=%s AND a.attnum>0 AND NOT a.attisdropped AND format_type(a.atttypid,a.atttypmod) IN ('jsonb','json')")
    return {r[0] for r in conn.execute(q, (table,)).fetchall()}


def export_small(conn, table, outs):
    cur = conn.execute(f"SELECT * FROM {table}")
    cols = [d.name for d in cur.description]
    rows = cur.fetchall()
    t = to_arrow(cols, rows, json_columns(conn, table), do_scrub=True)
    for out in outs:
        out.mkdir(parents=True, exist_ok=True)
        pq.write_table(t, out / f"{table}.parquet", compression="zstd", compression_level=9)
    print(f"  {table}: {t.num_rows:,} rows")


def export_large(conn, table, order, shard_rows, out: Path):
    out = out / table
    out.mkdir(parents=True, exist_ok=True)
    jcols = json_columns(conn, table)
    shard, n, t0 = 0, 0, time.time()
    with conn.cursor(name=f"exp_{table}") as cur:
        cur.itersize = 200_000
        cur.execute(f"SELECT * FROM {table} ORDER BY {order}")
        cols = None
        while True:
            rows = cur.fetchmany(shard_rows)
            if not rows:
                break
            cols = cols or [d.name for d in cur.description]
            t = to_arrow(cols, rows, jcols, do_scrub=False)
            pq.write_table(t, out / f"{table}-{shard:05d}.parquet", compression="zstd", compression_level=6)
            n += t.num_rows
            shard += 1
            print(f"  {table}: {n:,} rows, {shard} shards, {time.time() - t0:.0f}s", flush=True)


def export_trajectories(src: Path, out: Path, rows_per_file=1_000_000):
    """Consolidate the ~16k per-match files into a few large shards per kind (decisions / rewards)."""
    for kind in ("decisions", "rewards"):
        files = sorted(src.rglob(f"*.{kind}.parquet"))
        if not files:
            continue
        dst = out / "trajectories" / kind
        dst.mkdir(parents=True, exist_ok=True)
        writer, shard, in_shard, total = None, 0, 0, 0
        schema = None
        for f in files:
            parts = {k: v for k, v in (p.split("=", 1) for p in f.parent.parts if "=" in p)}
            t = pq.read_table(f)
            t = t.append_column("rules_hash", pa.array([parts.get("rules")] * t.num_rows, pa.string()))
            t = t.append_column("obs_hash", pa.array([parts.get("obs")] * t.num_rows, pa.string()))
            if schema is None:
                schema = t.schema
            try:
                t = t.cast(schema)
            except (pa.ArrowInvalid, ValueError):
                t = t.select([c for c in schema.names if c in t.column_names])
                missing = [c for c in schema.names if c not in t.column_names]
                for c in missing:
                    t = t.append_column(c, pa.nulls(t.num_rows, schema.field(c).type))
                t = t.select(schema.names).cast(schema)
            if writer is None:
                writer = pq.ParquetWriter(dst / f"{kind}-{shard:05d}.parquet", schema,
                                          compression="zstd", compression_level=6)
            writer.write_table(t)
            in_shard += t.num_rows
            total += t.num_rows
            if in_shard >= rows_per_file:
                writer.close(); writer, in_shard = None, 0; shard += 1
                print(f"  trajectories/{kind}: {total:,} rows", flush=True)
        if writer:
            writer.close()
        print(f"  trajectories/{kind}: {total:,} rows from {len(files):,} files")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dsn", required=True)
    ap.add_argument("--small-out", type=Path, required=True)
    ap.add_argument("--full-out", type=Path, required=True)
    ap.add_argument("--traj-src", type=Path)
    ap.add_argument("--skip-large", action="store_true")
    a = ap.parse_args()

    import psycopg
    with psycopg.connect(a.dsn) as conn:
        print("small tables")
        for t in SMALL + VIEWS:
            export_small(conn, t, [a.small_out, a.full_out / "tables"])
        if not a.skip_large:
            print("large tables")
            for t, (order, n) in LARGE.items():
                export_large(conn, t, order, n, a.full_out)
    if a.traj_src and not a.skip_large:
        print("trajectories")
        export_trajectories(a.traj_src, a.full_out)


if __name__ == "__main__":
    main()
