-- Victory-points race (06.10): zones now win through BattleWinReason 'PointsReached' (filling the points bar),
-- not 'AllZonesHeld'. won_on_zones counts both, so the column keeps its meaning across the rule change.
DROP MATERIALIZED VIEW IF EXISTS mv_outcomes;

CREATE MATERIALIZED VIEW IF NOT EXISTS mv_outcomes AS
SELECT m.run_id,
       m.mode,
       m.rules_hash,
       count(*)                                                        AS matches,
       avg((o.winner = 'red')::int)::numeric(5,3)                      AS red_win_rate,
       avg((o.winner = 'blue')::int)::numeric(5,3)                     AS blue_win_rate,
       avg(o.is_draw::int)::numeric(5,3)                               AS draw_rate,
       avg(m.tick_count::float / NULLIF(m.ticks_per_second, 0))::numeric(8,1) AS avg_seconds,
       count(*) FILTER (WHERE o.reason IN ('AllZonesHeld', 'PointsReached')) AS won_on_zones,
       count(*) FILTER (WHERE o.reason = 'ArmyDestroyed')              AS won_on_wipeout,
       count(*) FILTER (WHERE o.reason = 'TimeExpired')                AS decided_on_time,
       count(*) FILTER (WHERE o.tiebreak IS NOT NULL AND o.tiebreak <> 'None') AS decided_on_tiebreak
FROM match m
JOIN match_outcome o ON o.match_id = m.id
WHERE m.status = 'complete'
GROUP BY m.run_id, m.mode, m.rules_hash;

CREATE UNIQUE INDEX IF NOT EXISTS mv_outcomes_key ON mv_outcomes (run_id, mode, rules_hash);
