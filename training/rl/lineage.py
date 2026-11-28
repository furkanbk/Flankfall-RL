"""The human-readable history of every training run: Training/runs/LINEAGE.md.

WHY. Checkpoints are only numbers (Commander-93583.pt) and a backup is a zip of many runs. Months later the question
is "what was this model, what changed before it, and how good was it?" — the answer lives in each run's run.json
(origin, label, notes, journal, fingerprints, sessions, evaluations), and this module renders all of them into one
markdown file. It is regenerated whenever that history changes (run created, session ended, evaluation, note, backup)
and it sits in runs/, which every backup zip includes — so any backup is self-describing.

Pure view: it never changes run data. Writing it can never block training (callers ignore its errors).
"""
from __future__ import annotations

from datetime import datetime
from pathlib import Path

from rl import paths, runs

LINEAGE_FILE = "LINEAGE.md"


def path() -> Path:
    return paths.RUNS / LINEAGE_FILE


def _short(h: str | None) -> str:
    return (h or "")[:12] or "?"


def _origin(run: dict) -> str:
    if run.get("from_scratch"):
        return "**FRESH** (random weights)"
    if run.get("initialized_from"):
        lin = run.get("lineage") or {}
        return (f"initialised from `{run['initialized_from']}` at its step {lin.get('parent_step', '?'):,}"
                if isinstance(lin.get("parent_step"), int) else f"initialised from `{run['initialized_from']}`")
    return "first run"


def _fmt_time(iso: str | None) -> str:
    if not iso:
        return "?"
    try:
        return datetime.fromisoformat(iso).astimezone().strftime("%Y-%m-%d %H:%M")
    except ValueError:
        return iso


def _tactics_cell(e: dict) -> str:
    """Compact policy tactics of an evaluation (rl/tactics.py), or blank for evaluations made before 02.10."""
    t = (e.get("tactics") or {}).get("policy")
    if not t:
        return ""
    return (f"hidden {t['hidden_pct']}% · cover attacks {t['ambush_attack_pct']}% · flanks {t['flanks_per_match']} · "
            f"pincers {t['pincers_per_match']} · pileup {t['zone_pileup']}")


def render() -> str:
    ids = runs.all_ids()
    out = ["# Training lineage", "",
           "Generated from each run's `run.json` (do not edit by hand — use `train.cmd note \"…\"` or "
           "`train --label/--note`). Newest run first. Steps are the run's own; *global* adds the ancestors' steps. "
           "Training-wide decisions (reward, curriculum, opponents) and their evidence: `DECISIONS.md`.", ""]
    current = runs.current_id()
    for run_id in sorted(ids, reverse=True):
        try:
            run = runs.load(run_id)
        except Exception:
            continue
        label = run.get("label") or ""
        title = f"## {run_id}" + (f" — `{label}`" if label else "") + (" *(current)*" if run_id == current else "")
        out += [title, ""]
        out.append(f"- **Created:** {_fmt_time(run.get('created_at'))} · **Origin:** {_origin(run)}")
        fp = run.get("fingerprint") or {}
        out.append(f"- **Game fingerprint:** sim `{_short(fp.get('sim_hash'))}` · rules `{_short(fp.get('rules_hash'))}` · "
                   f"obs `{_short(fp.get('obs_hash'))}` ({fp.get('obs_shape', '?')})")
        if run.get("build_dir"):
            out.append(f"- **Build:** `{Path(run['build_dir']).name}`")
        try:
            last = runs.last_step(run_id)
            out.append(f"- **Steps:** {last:,} (global {runs.global_step(run, last):,})")
        except Exception:
            pass
        if run.get("notes"):
            out += ["", "**Why this run exists:** " + run["notes"]]
        journal = run.get("journal") or []
        if journal:
            out += ["", "**Journal**", ""]
            for j in journal:
                out.append(f"- {_fmt_time(j.get('at'))} — {j.get('text', '')}")
        sessions = run.get("sessions") or []
        if sessions:
            out += ["", "**Sessions**", "", "| # | started | mode | steps | stop |", "|---|---|---|---|---|"]
            for s in sessions:
                steps = f"{s.get('step_start', '?'):,} → {s['step_end']:,}" if isinstance(s.get("step_end"), int) \
                    else f"{s.get('step_start', '?')} → …"
                bc = " +BC" if s.get("bc") else ""
                out.append(f"| {s.get('no')} | {_fmt_time(s.get('started_at'))} | {s.get('mode', '?')}{bc} | {steps} | "
                           f"{s.get('stop_reason') or 'running'} |")
        evals = run.get("evaluations") or []
        if evals:
            out += ["", "**Evaluations** (policy vs the fixed scripted commander)", "",
                    "| date | step | layout | W-L-D | win rate | tactics (policy) | note |", "|---|---|---|---|---|---|---|"]
            for e in evals:
                n = e.get("wins", 0) + e.get("losses", 0) + e.get("draws", 0)
                rate = f"{(e.get('wins', 0) + 0.5 * e.get('draws', 0)) / n:.0%}" if n else "?"
                step = f"{e['step']:,}" if isinstance(e.get("step"), int) else "?"
                out.append(f"| {_fmt_time(e.get('at'))} | {step} | {e.get('layout', '?')} | "
                           f"{e.get('wins', 0)}-{e.get('losses', 0)}-{e.get('draws', 0)} | {rate} | {_tactics_cell(e)} | "
                           f"{e.get('note', '')} |")
        out.append("")
    return "\n".join(out) + "\n"


def write() -> Path | None:
    """Regenerate runs/LINEAGE.md. Never raises (history must not block training)."""
    try:
        paths.RUNS.mkdir(parents=True, exist_ok=True)
        p = path()
        p.write_text(render(), encoding="utf-8")
        return p
    except Exception:
        return None
