-- RL telemetry schema — RL-DESIGN §5.3 (+ §10.7 session accounting).
--
-- EVENT-SOURCED AND APPEND-ONLY. Nothing is ever UPDATEd except the two bookkeeping columns noted
-- below; every statistic is a view over these rows, so "I want a new statistic" is a new view, not a
-- re-run of thousands of matches.
--
-- VERSION AND FILTER, NEVER TRUNCATE (§6 rule 5). Every match carries sim_hash / rules_hash /
-- obs_hash / map_hash, computed automatically by the build (§9). An incompatible change tags a new
-- boundary; nothing is deleted.
--
-- PII (§4.4): no personal data in this schema. Stage 2 players will be referenced by an opaque
-- player_uuid only; accounts live in a separate, deletable table.

CREATE TABLE IF NOT EXISTS ruleset (
    rules_hash   text PRIMARY KEY,
    sim_hash     text        NOT NULL,
    obs_hash     text        NOT NULL,
    values       jsonb       NOT NULL,          -- full canonical dump of gameplay data (§9.6)
    created_at   timestamptz NOT NULL DEFAULT now()
);

-- Maps are variety, not rules (§8.6): recorded per match, never block a resume.
CREATE TABLE IF NOT EXISTS map (
    map_hash     text PRIMARY KEY,
    map_id       text        NOT NULL,
    layout       jsonb,                         -- authored zones, deployment cells
    created_at   timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS training_run (
    run_id           text PRIMARY KEY,
    created_at       timestamptz NOT NULL DEFAULT now(),
    initialized_from text REFERENCES training_run(run_id),
    sim_hash         text NOT NULL,
    rules_hash       text NOT NULL,
    obs_hash         text NOT NULL,
    build_dir        text NOT NULL,
    config           jsonb,
    notes            text
);

-- §10.7 — one row per sitting at the machine. ended_at / step_end / stop_reason are the only
-- columns ever updated (a session is inserted when it starts and closed when it ends).
CREATE TABLE IF NOT EXISTS training_session (
    run_id       text        NOT NULL REFERENCES training_run(run_id),
    session_no   int         NOT NULL,
    started_at   timestamptz NOT NULL,
    ended_at     timestamptz,
    step_start   bigint,
    step_end     bigint,
    stop_reason  text CHECK (stop_reason IN ('graceful', 'crash', 'timeout')),
    sim_hash     text NOT NULL,
    rules_hash   text NOT NULL,
    PRIMARY KEY (run_id, session_no)
);

-- Pool snapshots and scripted opponents: the permanent model lineage + Elo history (§10.8).
CREATE TABLE IF NOT EXISTS agent_version (
    id              bigserial PRIMARY KEY,
    run_id          text REFERENCES training_run(run_id),
    kind            text NOT NULL CHECK (kind IN ('policy', 'scripted')),
    step            bigint,
    checkpoint_uri  text,
    obs_hash        text,
    elo             double precision,
    created_at      timestamptz NOT NULL DEFAULT now(),
    UNIQUE (run_id, kind, step)
);

CREATE TABLE IF NOT EXISTS match (
    id            uuid PRIMARY KEY,
    run_id        text,                         -- null for canary / record / watch matches
    mode          text        NOT NULL,         -- selfplay | eval | record | canary | watch
    status        text        NOT NULL CHECK (status IN ('complete', 'aborted')),
    rules_hash    text        NOT NULL,
    sim_hash      text        NOT NULL,
    obs_hash      text        NOT NULL,
    map_hash      text        NOT NULL,
    seed          bigint,
    layout        jsonb,                        -- the randomised zones actually played
    started_at    timestamptz,
    ended_at      timestamptz,
    tick_count    int,
    ticks_per_second int,
    source_file   text        NOT NULL,
    ingested_at   timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS match_rules_idx ON match (rules_hash, obs_hash);
CREATE INDEX IF NOT EXISTS match_run_idx   ON match (run_id, mode);

CREATE TABLE IF NOT EXISTS match_participant (
    match_id          uuid NOT NULL REFERENCES match(id),
    team              text NOT NULL,
    controller        text NOT NULL,            -- policy | scripted
    agent_version_id  bigint REFERENCES agent_version(id),
    loadout           jsonb,
    PRIMARY KEY (match_id, team)
);

-- The frozen envelope (§5.1): m, t, team, e, v, p  →  match_id, tick, team, event_type, schema_version, payload.
-- Partitioning by month (§4.2 step 2) is deferred until the volume asks for it.
CREATE TABLE IF NOT EXISTS match_event (
    match_id        uuid  NOT NULL REFERENCES match(id),
    seq             int   NOT NULL,              -- line number in the source file: idempotent re-ingest
    tick            int   NOT NULL,
    team            text,
    event_type      text  NOT NULL,
    schema_version  int   NOT NULL,
    payload         jsonb NOT NULL,
    PRIMARY KEY (match_id, seq)
);
CREATE INDEX IF NOT EXISTS match_event_type_idx ON match_event (event_type);

CREATE TABLE IF NOT EXISTS match_snapshot (
    match_id  uuid  NOT NULL REFERENCES match(id),
    tick      int   NOT NULL,
    state     jsonb NOT NULL,
    PRIMARY KEY (match_id, tick)
);

CREATE TABLE IF NOT EXISTS match_outcome (
    match_id     uuid PRIMARY KEY REFERENCES match(id),
    winner       text,                          -- null on a draw or an aborted match
    reason       text,
    tiebreak     text,
    is_draw      boolean NOT NULL,
    final_state  jsonb
);
