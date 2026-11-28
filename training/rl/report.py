"""The thesis report — a single HTML page built from the training database (07.10).

    report/thesis_template.html  + one database export  →  report/flankfall_thesis.html

The page (setup, method, dataset, runs, learning signals, evaluations, every match) is the one published as the
"Flankfall RL Commander" artifact. Nothing here publishes: the supervisor rebuilds the file after every session, and
Claude republishes it to the same link (see .claude/skills/train/SKILL.md).

Everything in the page is read from Postgres — matches, sessions, runs, Elo, evaluations and the learning curves
in training_metric — so the report can never disagree with the database. Matches are written as compact rows with
dictionary-coded strings (~2 MB for 40k matches), which the page pages and filters client-side.
"""
from __future__ import annotations

import datetime
import decimal
import json

from rl import paths

REPORT_DIR = paths.TRAINING / "report"
TEMPLATE = REPORT_DIR / "thesis_template.html"
OUTPUT = REPORT_DIR / "flankfall_thesis.html"

CURVE_TAGS = ["Environment/Cumulative Reward", "Environment/Group Cumulative Reward", "Losses/Policy Loss",
              "Losses/Value Loss", "Policy/Entropy", "Losses/Pretraining Loss", "Self-play/ELO"]


def export(conn) -> dict:
    """Every table the page shows, as one JSON-ready dict."""
    q = lambda sql, *a: conn.execute(sql, a).fetchall()
    out: dict = {}

    out["summary"] = dict(
        matches=q("select count(*) from match")[0][0],
        complete=q("select count(*) from match where status='complete'")[0][0],
        events=q("select count(*) from match_event")[0][0],
        snapshots=q("select count(*) from match_snapshot")[0][0],
        runs=q("select count(*) from training_run")[0][0],
        sessions=q("select count(*) from training_session")[0][0],
        steps=int(q("select coalesce(sum(step_end-step_start),0) from training_session")[0][0]),
        hours=float(q("select coalesce(sum(extract(epoch from ended_at-started_at))/3600,0) from training_session")[0][0]),
        first=str(q("select min(started_at)::date from match")[0][0]),
        last=str(q("select max(started_at)::date from match")[0][0]),
        curve_points=q("select count(*) from training_metric")[0][0],
        models=q("select count(*) from agent_version")[0][0],
    )

    out["modes"] = [list(r) for r in q("""
        select m.mode, count(*),
          count(*) filter (where o.reason in ('PointsReached','AllZonesHeld')),
          count(*) filter (where o.reason='ArmyDestroyed'),
          count(*) filter (where o.reason='TimeExpired' and not o.is_draw),
          count(*) filter (where o.is_draw),
          count(*) filter (where m.status='aborted'),
          round(avg(m.tick_count::numeric/nullif(m.ticks_per_second,0)),0)
        from match m left join match_outcome o on o.match_id=m.id group by 1 order by 2 desc""")]

    rows = q("""
        select r.run_id, r.initialized_from, r.created_at::date, count(s.*),
               coalesce(sum(s.step_end-s.step_start),0),
               coalesce(sum(extract(epoch from s.ended_at-s.started_at))/3600,0),
               (select value from training_metric t where t.run_id=r.run_id and t.tag='Self-play/ELO' order by step desc limit 1),
               coalesce(r.notes,'')
        from training_run r left join training_session s on s.run_id=r.run_id
        group by r.run_id order by r.created_at""")
    out["runs"] = [[a, b, str(d), n, int(st), round(float(h), 1), None if e is None else round(e), (nt or "")[:140]]
                   for a, b, d, n, st, h, e, nt in rows]

    out["evals"] = [[r[0], str(r[1]), str(r[2])[:16], int(r[3]), int(r[4]), int(r[5])] for r in q("""
        select m.run_id, min(m.started_at)::date, min(m.started_at),
               count(*), count(*) filter (where o.winner = p.team), count(*) filter (where o.is_draw)
        from match m join match_outcome o on o.match_id=m.id
        join match_participant p on p.match_id=m.id and p.controller='policy'
        where m.mode='eval' and m.status='complete' group by m.run_id order by 3""")]

    curves = []
    for (run,) in q("select distinct run_id from training_metric where kind='train' order by 1"):
        row = [run]
        for t in CURVE_TAGS:
            v = q("""select (array_agg(value order by step))[1], (array_agg(value order by step desc))[1], count(*)
                     from training_metric where run_id=%s and tag=%s""", run, t)[0]
            row.append(None if v[2] == 0 else [round(v[0], 4), round(v[1], 4)])
        curves.append(row)
    out["curve_tags"] = CURVE_TAGS
    out["curves"] = curves

    latest = q("select run_id from training_run order by created_at desc limit 1")[0][0]
    cfg = (q("select config from training_run where run_id=%s", latest)[0][0] or {}).get("behaviors", {}).get("Commander", {})
    net = cfg.get("network_settings", {})
    out["hyper"] = dict(trainer=cfg.get("trainer_type"), **cfg.get("hyperparameters", {}),
                        hidden_units=net.get("hidden_units"), num_layers=net.get("num_layers"),
                        gamma=cfg.get("reward_signals", {}).get("extrinsic", {}).get("gamma"),
                        time_horizon=cfg.get("time_horizon"), summary_freq=cfg.get("summary_freq"),
                        self_play_window=cfg.get("self_play", {}).get("window"),
                        self_play_swap_steps=cfg.get("self_play", {}).get("swap_steps"),
                        bc_strength=(cfg.get("behavioral_cloning") or {}).get("strength"))
    rw = q("""select e.payload->'reward' from match_event e join match m on m.id=e.match_id
              where m.run_id=%s and e.event_type='match_start' limit 1""", latest)
    out["reward"] = rw[0][0] if rw else {}

    dicts: dict[str, list] = {"run": [], "mode": [], "ctl": [], "reason": []}
    index: dict[str, dict] = {k: {} for k in dicts}

    def code(kind, v):
        v = v or ""
        i = index[kind].get(v)
        if i is None:
            i = index[kind][v] = len(dicts[kind])
            dicts[kind].append(v)
        return i

    def n(x):
        return None if x is None else int(float(x))

    winner_code = {"red": 1, "blue": 2}
    matches = []
    for (t, run, mode, st, rc, bc, win, reason, draw, secs, vr, vb, zr, zb, fl) in q("""
            select m.started_at, m.run_id, m.mode, m.status,
                   max(p.controller) filter (where p.team='red'), max(p.controller) filter (where p.team='blue'),
                   o.winner, o.reason, o.is_draw,
                   round(m.tick_count::numeric/nullif(m.ticks_per_second,0)),
                   o.final_state->'victory_points'->>'red', o.final_state->'victory_points'->>'blue',
                   o.final_state->'zones_held'->>'red', o.final_state->'zones_held'->>'blue',
                   o.final_state->>'zone_flips'
            from match m left join match_outcome o on o.match_id=m.id
            left join match_participant p on p.match_id=m.id
            group by m.id, o.match_id order by m.started_at"""):
        result = 3 if st == "aborted" else (0 if draw else winner_code.get(win, 0))
        matches.append([t.strftime("%m-%d %H:%M") if t else "", code("run", run), code("mode", mode),
                        code("ctl", rc), code("ctl", bc), result, code("reason", "Aborted" if st == "aborted" else reason),
                        n(secs), n(vr), n(vb), n(zr), n(zb), n(fl)])
    out["dicts"] = dicts
    out["matches"] = matches
    return out


def _json_default(o):
    if isinstance(o, decimal.Decimal):
        return float(o)
    if isinstance(o, (datetime.date, datetime.datetime)):
        return str(o)
    raise TypeError(type(o))


def build(conn) -> dict:
    """Export the database and write report/flankfall_thesis.html. Returns a short summary."""
    data = export(conn)
    blob = json.dumps(data, separators=(",", ":"), default=_json_default).replace("</", "<\\/")
    page = TEMPLATE.read_text(encoding="utf-8")
    page = page.replace("__DATA__", blob).replace("__EXPORTED__", datetime.datetime.now().strftime("%Y-%m-%d %H:%M"))
    OUTPUT.write_text(page, encoding="utf-8")
    last = data["evals"][-1] if data["evals"] else None
    return {"path": OUTPUT, "matches": len(data["matches"]), "evals": len(data["evals"]),
            "last_eval": f"{last[4]}/{last[3]}" if last else "none", "mb": OUTPUT.stat().st_size / 1e6}
