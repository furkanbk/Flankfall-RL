# RL training — how to run it

Design and every *why*: [`docs/RL-DESIGN.md`](../docs/RL-DESIGN.md). This file is the *how*.

All commands go through one entry point:

```
Training\train.cmd <command>
```

(It runs `python -m rl` in the training venv — Python 3.10.12, mlagents 1.2.0.dev0, torch 2.2.2+cpu —
from `config/local.json`.)

## The everyday loop

| You want | Command |
|---|---|
| Train for a while | `train.cmd train --hours 2` |
| See how it is going | `train.cmd status` |
| Stop early (a final checkpoint is always written) | `train.cmd stop` |
| See what changed in the game since the current run | `train.cmd diff` |
| Measure the model against the fixed scripted opponent on the held-out map | `train.cmd evaluate` (60 matches by default) |
| Pull a trained policy back towards the scripted commander this session (demos needed) | `train.cmd train --hours 1 --bc` |
| Stop behaviour cloning for a run that started with it (it otherwise stays on, at constant strength, every resume) | `train.cmd train --hours 1 --no-bc` |
| Change the cloning strength (kept by later resumes; default 0.5) | `train.cmd train --hours 1 --bc-strength 0.2` |
| Branch a NEW run from an exact earlier checkpoint (found in `results/` or in the backup zips) | `train.cmd train --hours 2 --from-checkpoint commander_009@432922 --bc --label …` |
| Describe a NEW run (tag goes into backup zip names; note says why it exists) | `train.cmd train --hours 1 --fresh --label fresh-bc-fog --note "…"` |
| Add a journal entry to the current run (what changed / what was observed) | `train.cmd note "…"` |
| Read the whole history: every run's origin, label, notes, sessions and evaluations | `runs/LINEAGE.md` (also inside every backup) |
| Judge a run on its CURRENT curriculum stage (0 = short/small/one zone) instead of the full game | `train.cmd evaluate --matches 40 --stage 0` |
| See HOW it plays, not only whether it wins: every `evaluate` also prints a tactics table (policy vs scripted: time hidden in bushes, zone blocked unseen, attacks from cover, flanks, pincers, zone pile-up) and stores it with the evaluation | (automatic) |
| Graphs | `train.cmd tensorboard` (prints the command) |

`train` decides by itself whether to **resume**, **start the first run**, or — when the game's code or
rules changed — **show you the diff and start a new run initialised from the old one** (one `[y/N]`,
or `--yes`). It never starts from random weights unless you pass `--fresh` or the observation *shape*
changed. It runs **detached**: closing the terminal (or the Claude session) does not stop it. It keeps
the machine awake, checkpoints every ~10–15 min, and stops *gracefully* at the deadline.

## When the game changed

1. In Unity: **Tools ▸ RL ▸ Build Training Player**. Builds go to `builds/<sim>-<rules>-<level>/` and are
   never overwritten; an unchanged game is not rebuilt.
2. `train.cmd train --hours 2` — the first session on a new build runs the **canary** (8 fixed-seed
   scripted matches, ~a few minutes) and warns if the game *plays* differently from the previous build.
3. A code/rules change starts a **new run initialised from the previous one** (confirm with `--yes`).
   mlagents carries only the weights over, so the launcher records a `lineage` block in the new
   `run.json` (parent, `step_offset` = steps the policy already trained, `elo_start`) and uses it to:
   shift the curriculum's progress thresholds so every lesson still starts at the same **global** step,
   start self-play Elo at the parent's final rating, and show `global step` / lineage hours in `status`.
   Behaviour cloning from demos is applied only to runs from scratch, never to an initialised policy.
   TensorBoard and the DB keep per-run steps; add `step_offset` to line runs up.

## One-time / occasional

| | Command |
|---|---|
| Check the whole setup | `train.cmd doctor` |
| Start / migrate the database (Docker Desktop must be running) | `train.cmd db up` |
| Record scripted demonstrations for behaviour cloning (used by the next *new* run) — each scripted side plays a style rolled from `scriptedStyleWeights` (rush / bait-and-flank) | `train.cmd record-demos --matches 40 --procs 4` |
| Validate a scripted teacher style against another before cloning it (scripted vs scripted, prints W-L and both tactics columns) | `train.cmd duel --red bait --blue rush --stage 1 --matches 100` |
| Measure the model against another scripted style (rush is the fixed reference; others are tagged in the evaluation id and shown separately in the report) | `train.cmd evaluate --style raider` |
| Rebuild the thesis report page `report/flankfall_thesis.html` from the database (also done after every session) | `train.cmd report` |
| Load match logs + TensorBoard learning curves (losses, entropy, reward, Elo → `training_metric`) → Postgres, trajectories → Parquet (also done after every session) | `train.cmd ingest` |
| Check the build speaks ML-Agents correctly (no training) | `train.cmd verify-env` |
| Back up now (also automatic after every session) | `train.cmd backup` |
| Recover on a fresh machine (newest backup; `--force` to overwrite existing data) | `train.cmd restore [zip]` |

### Backups

Every session ends with one zip in `backup_dir` (`config/local.json`, here
e.g. a cloud-synced folder); the newest `backup_keep`
(10) are kept. A zip holds `results/`, `pool/`, `runs/`, `config/`, `data/` and a `pg_dump` of the
database (~55 MB at 150k steps). Not included: `builds/` (rebuild in Unity, same code → same
fingerprint), `logs/demos/` (re-record), raw logs (already in the DB/Parquet), `db/.env`.
Recovery: install the venv + Docker, `train.cmd db up`, `train.cmd restore`, rebuild the player, `train`.

## Watching a match in the editor

Open `Assets/Scenes/Training/RLTraining.unity` and press Play (save your open scene first, or set it as
*Play Mode Start Scene*). With `RLTrainingSettings.editorMode = Watch`, both sides are the scripted
commander on randomised zone layouts, at real-time speed.

## Where things are

| Folder | What | In version control |
|---|---|---|
| `config/` | trainer YAMLs, `local.json` (machine paths) | yes |
| `rl/` | the Python tooling | yes |
| `sql/` | numbered schema migrations | yes |
| `db/` | `docker-compose.yml` (+ generated `.env` with the local password) | compose yes, `.env` no |
| `builds/` | immutable training players | no |
| `runs/` | one folder per run: `run.json`, per-session resolved config + log | no |
| `results/` | mlagents checkpoints (`.pt`), exports (`.onnx`), TensorBoard | no — in every backup |
| `pool/` | permanent ONNX snapshots (model lineage) | no — in every backup |
| `logs/` | what players write: `matches/`, `trajectories/`, `demos/` | no |
| `data/` | Parquet trajectories (`rules=…/obs=…/date=…/`) | no |
| `state/` | status, stop requests, supervisor logs | no |

Database: Postgres 16 in Docker, `127.0.0.1:5433`, database `strategy_rl`, user `rl`, password in
`db/.env`. Headline views: `mv_outcomes`, `mv_eval_vs_scripted`, `v_tiebreak_usage`, `v_run_compute`.

## Things that will bite (from the spike and the setup)

- **Never `pip install -U setuptools`** in the training venv — mlagents needs `setuptools<81`.
- **ML-Agents demos are one step late** (each observation is stored with the PREVIOUS action). `rl/demo_fix.py`
  realigns them inside `rl.mlagents_entry`; anything else that reads demos must go through `demo_fix.install()` too.
  `doctor` / `record-demos` fail if match-start labels are not mostly MOVE.
- **Early self-play Elo means nothing** (it is rated against snapshots of itself). Use `evaluate`.
- **The opponent pool restarts on every resume** (ML-Agents keeps it in memory); Elo itself persists.
- If you ever train against the **editor** instead of a build: stop Play mode *before* stopping the trainer, or the editor hangs.
