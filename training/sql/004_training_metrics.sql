-- Training curves in the database (07.10). ML-Agents writes its learning curves — policy / value / baseline / cloning
-- loss, entropy, learning rate, value estimate, cumulative reward, self-play Elo and the runner's Match/* stats — only
-- to TensorBoard event files under results/<run>/Commander/. `rl ingest` now copies every scalar into this table, so
-- the curves live next to the matches they came from and survive in the database dump inside every backup.
--
-- One row per (run, tag, step). `step` is the run's own trainer step (restarts at 0 in a run initialised from
-- another); `global_step` adds the steps of every ancestor run (runs/LINEAGE.md), so the whole lineage plots as one
-- curve. `kind` separates training runs from evaluation folders (<run>-eval-<stamp>), whose run_id is not a
-- training_run row — hence no foreign key.
CREATE TABLE IF NOT EXISTS training_metric (
    run_id       text             NOT NULL,
    kind         text             NOT NULL CHECK (kind IN ('train', 'eval')),
    parent_run   text             NOT NULL,      -- = run_id for training; the evaluated run for an eval folder
    tag          text             NOT NULL,      -- e.g. 'Losses/Policy Loss', 'Environment/Cumulative Reward'
    step         bigint           NOT NULL,
    global_step  bigint,
    wall_time    timestamptz      NOT NULL,
    value        double precision NOT NULL,
    PRIMARY KEY (run_id, tag, step)
);
CREATE INDEX IF NOT EXISTS training_metric_tag_idx ON training_metric (tag, parent_run, global_step);

-- Event files already copied, by size: a file that has not grown is skipped on the next ingest.
CREATE TABLE IF NOT EXISTS training_metric_file (
    path        text   PRIMARY KEY,
    size_bytes  bigint NOT NULL,
    ingested_at timestamptz NOT NULL DEFAULT now()
);
