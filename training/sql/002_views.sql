-- First analysis views (§5.3: everything downstream is rebuilt from events).
-- Materialised views are refreshed by the ingester after every load (`rl ingest`).
-- ABORTED MATCHES ARE EXCLUDED everywhere (§10.4: tag, keep, exclude).

-- Outcomes per run and mode: the headline table for the write-up.
CREATE MATERIALIZED VIEW IF NOT EXISTS mv_outcomes AS
SELECT m.run_id,
       m.mode,
       m.rules_hash,
       count(*)                                                        AS matches,
       avg((o.winner = 'red')::int)::numeric(5,3)                      AS red_win_rate,
       avg((o.winner = 'blue')::int)::numeric(5,3)                     AS blue_win_rate,
       avg(o.is_draw::int)::numeric(5,3)                               AS draw_rate,
       avg(m.tick_count::float / NULLIF(m.ticks_per_second, 0))::numeric(8,1) AS avg_seconds,
       count(*) FILTER (WHERE o.reason = 'AllZonesHeld')               AS won_on_zones,
       count(*) FILTER (WHERE o.reason = 'ArmyDestroyed')              AS won_on_wipeout,
       count(*) FILTER (WHERE o.reason = 'TimeExpired')                AS decided_on_time,
       count(*) FILTER (WHERE o.tiebreak IS NOT NULL AND o.tiebreak <> 'None') AS decided_on_tiebreak
FROM match m
JOIN match_outcome o ON o.match_id = m.id
WHERE m.status = 'complete'
GROUP BY m.run_id, m.mode, m.rules_hash;

CREATE UNIQUE INDEX IF NOT EXISTS mv_outcomes_key ON mv_outcomes (run_id, mode, rules_hash);

-- Policy vs the FIXED scripted opponent (spike friction #13: self-play Elo is not a skill signal early;
-- this is the absolute curve). One row per evaluated run.
CREATE MATERIALIZED VIEW IF NOT EXISTS mv_eval_vs_scripted AS
SELECT m.run_id,
       m.layout ->> 'source'                                           AS layout_source,  -- authored = held-out
       count(*)                                                        AS matches,
       avg((o.winner = p.team)::int)::numeric(5,3)                     AS policy_win_rate,
       avg(o.is_draw::int)::numeric(5,3)                               AS draw_rate,
       max(m.ended_at)                                                 AS last_eval_at
FROM match m
JOIN match_outcome o     ON o.match_id = m.id
JOIN match_participant p ON p.match_id = m.id AND p.controller = 'policy'
WHERE m.status = 'complete' AND m.mode = 'eval'
GROUP BY m.run_id, m.layout ->> 'source';

CREATE UNIQUE INDEX IF NOT EXISTS mv_eval_key ON mv_eval_vs_scripted (run_id, layout_source);

-- How often each rung of the time-limit cascade is needed (§7.5a). Many draws here means the
-- cascade is not doing its job.
CREATE OR REPLACE VIEW v_tiebreak_usage AS
SELECT m.mode, coalesce(o.tiebreak, 'None') AS tiebreak, o.is_draw, count(*) AS matches
FROM match m JOIN match_outcome o ON o.match_id = m.id
WHERE m.status = 'complete' AND o.reason = 'TimeExpired'
GROUP BY 1, 2, 3;

-- Compute honestly reported (§10.7): hours, sessions, crashes per run.
CREATE OR REPLACE VIEW v_run_compute AS
SELECT run_id,
       count(*)                                                        AS sessions,
       round(sum(extract(epoch FROM (coalesce(ended_at, now()) - started_at))) / 3600.0, 2) AS hours,
       count(*) FILTER (WHERE stop_reason = 'crash')                   AS crashes,
       max(step_end)                                                   AS last_step
FROM training_session
GROUP BY run_id;
