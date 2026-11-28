# Flankfall-RL

Reinforcement-learning commander for **Flankfall**, a real-time tactics game built in Unity: the training
pipeline, the agent definition (observations, actions, reward), the trained policies and the full self-play
telemetry dataset.

This repository contains **only the RL part** of the project. The game itself (units, combat, maps, art,
audio, networking) is private, so the Unity scripts in [`unity/`](unity/) are published as a reference
for how the agent is defined. They do not compile without the game.

| | |
|---|---|
| Algorithm | MA-POCA (Unity ML-Agents 1.2.0.dev0 / `com.unity.ml-agents` 4.0.0), self-play with an opponent pool, optional behaviour cloning from scripted teachers |
| Agent | one shared-weight policy per **army** (not per unit); 2–16 armies per side |
| Training | 29 runs, 96 sessions, ~132 h of CPU training, 12.4 M agent steps (2026-09-21 → 2026-10-19) |
| Data | 47,684 matches · 45.5 M events · 835 k state snapshots · 7.96 M (observation, action) decision rows |
| Evaluation | win rate vs. a fixed scripted commander on a held-out authored map (60–120 matches per evaluation) |

## Problem

Two sides fight over capture zones on a 3-D battlefield. Each side buys armies with income from held
zones, and wins by holding every zone, reaching the points target, destroying the enemy, or on a
tiebreak when the clock runs out. Fog of war hides unspotted enemies; bushes conceal armies inside them.
The RL agent replaces the commander: it decides **what each army does next**. Moving, fighting and
formations of the individual soldiers stay with the game's existing unit AI.

## Agent definition

Defined in a single place, [`unity/RL/CommanderObsLayout.cs`](unity/RL/CommanderObsLayout.cs). Its
`Describe()` output is hashed (`obs_hash`) so data and checkpoints are never mixed across layouts.

**Observation** (egocentric, relative to the deciding army):

| Sensor | Shape | Content |
|---|---|---|
| `VectorSensor` | 300 | self army (size, health, in-combat, order in force, formation, capability stats), global state (wallet, income, strength ratios, remaining time, purchasable cards), concealment, victory points, and a radius-4 hex terrain disc (61 cells × walkable / height delta / occupancy balance / bush cover) |
| `Armies` (BufferSensor) | up to 16 × 24 | every own and **spotted** enemy army: relative offset, size, health, capability vector, seconds since last seen, teammates' current orders |
| `Zones` (BufferSensor) | up to 8 × 20 | each capture zone: relative offset, owner, capture progress, contested, scoring state |

**Action** (four discrete branches, illegal choices masked):

| Branch | Size | Meaning |
|---|---|---|
| action type | 4 | Hold / Move / Attack / Retreat |
| target | 61 | a hex in the radius-4 disc around the army (relative, so it transfers across maps) |
| formation | 4 | Line / Column / Square / Deep |
| purchase | 5 | no purchase, or one of 4 army cards |

**Reward** ([`unity/RL/CommanderRewardShaper.cs`](unity/RL/CommanderRewardShaper.cs)): terminal ±1 for a win
or loss (±0.2 when only a time-limit tiebreak decided it), plus potential-based, antisymmetric shaping
(Ng, Harada & Russell, 1999) on zone control and capture progress, army value, income, the victory-point
lead and the projected points race, using the trainer's own γ = 0.999 so the shaping cannot
change the optimal policy. The derivation and every rejected alternative are in
[`docs/RL-DESIGN.md`](docs/RL-DESIGN.md) §7.

**Curriculum:** short, small, one-zone matches first. Match length, army count and zone count grow with
training progress. Zone layouts are randomised every episode (fairness-checked), and one authored map is
kept out of training for evaluation.

## Repository layout

| Path | What |
|---|---|
| [`training/rl/`](training/rl/) | Python tooling (`python -m rl …`): launcher and session supervisor around `mlagents-learn`, checkpoint/lineage handling, evaluation, scripted-teacher duels, behaviour-cloning demo fix, telemetry ingest into Postgres/Parquet, report generator. See [`training/README.md`](training/README.md). |
| [`training/config/`](training/config/) | trainer YAMLs (MA-POCA hyperparameters, self-play, curriculum). Copy `local.example.json` → `local.json` for machine paths. |
| [`training/sql/`](training/sql/) | Postgres schema migrations and analysis views |
| [`training/db/`](training/db/) | `docker-compose.yml` for the local Postgres 16 |
| [`training/runs/`](training/runs/) | `LINEAGE.md` (every run, its parent, notes, evaluations) and `DECISIONS.md` (why each change was made, with evidence) |
| [`training/report/`](training/report/) | generated results report (`flankfall_thesis.html`) and its template |
| [`training/analysis/`](training/analysis/) | one-off behaviour analyses (zone races, raids) |
| [`unity/RL/`](unity/RL/) | Unity C# agent: `CommanderAgent`, observation/action layout, reward shaper, `MatchRunner` (headless match loop), scripted teachers (`ScriptedCommander`, `BaitAndFlankTeacher`, `RaiderTeacher`), zone randomiser, telemetry writers, build fingerprinting, unit tests. **Reference only.** |
| [`models/`](models/) | milestone policies as ONNX (Unity Sentis/Barracuda format) |
| [`data/tables/`](data/tables/) | the small database tables as Parquet (runs, sessions, model versions, matches, participants, outcomes, learning curves) |
| [`scripts/export_dataset.py`](scripts/export_dataset.py) | the script that produced the dataset from the training database |
| [`docs/RL-DESIGN.md`](docs/RL-DESIGN.md) | full design document: formulation, storage, logging, reward, map generalisation, change detection, checkpointing |

## Dataset

The full dataset (~1.5 GB of Parquet) is on Hugging Face: **[huggingface.co/datasets/GradAscend/Flankfall-RL](https://huggingface.co/datasets/GradAscend/Flankfall-RL)**.
The small tables are also in [`data/tables/`](data/tables/), so most of the analysis works from this
repository alone.

| Table | Rows | One row is |
|---|---|---|
| `match` | 47,684 | one match: mode (`selfplay`, `eval`, `record`, `duel`, `play`, `watch`), seed, randomised zone layout, rules/sim/obs/map hashes, duration in ticks |
| `match_participant` | 95,368 | one side of a match: controller (`policy` or `scripted[:style]`), model version, starting loadout |
| `match_outcome` | 47,684 | winner, end reason (`AllZonesHeld` 35 %, `ArmyDestroyed` 34 %, `PointsReached` 17 %, `TimeExpired` 12 %, aborted 1 %), tiebreak, final state |
| `match_event` | 45,511,485 | one logged event (JSON payload): `decision` (36 M), `zone_progress`, `unit_died`, `damage_tick`, `engagement_start/end`, `army_spawned/destroyed`, `economy_tick`, `purchase`, `zone_flip`, `match_start/end` |
| `match_snapshot` | 834,893 | full state of a match at a tick: every army's position, size, combat state; every zone's owner and progress |
| `trajectories/decisions` | 7,956,487 | one agent decision: the exact observation tensors (`vector`, `armies`, `zones`) and the chosen action (`action_type`, `target_cell`, `formation`, `purchase`), per army per decision tick (8,281 matches; 2.9 M rows are scripted-commander decisions) |
| `trajectories/rewards` | 843,638 | the reward paid to red at one decision tick (`reward_red`; blue gets its negative) |
| `training_metric` | 36,383 | a TensorBoard scalar (policy/value loss, entropy, cumulative reward, ELO, …) at a training step |
| `training_run` / `training_session` / `agent_version` | 29 / 96 / 76 | experiment lineage: configs, parents, notes, checkpoints, Elo |
| `mv_eval_vs_scripted` | 63 | summary: policy win rate per evaluation run |

Matches are balanced by construction (red 22,987 wins vs blue 23,711, 587 draws). Most data is
self-play between policy snapshots, so it is not a dataset of human play.

```python
import pandas as pd
evals = pd.read_parquet("data/tables/mv_eval_vs_scripted.parquet")
outcomes = pd.read_parquet("data/tables/match_outcome.parquet")
```

## Results

The first lineage needed ~2 M steps to match the scripted teacher on the one-zone curriculum stage.
On the full game with fog of war and the held-out map, the latest policy (`commander_029`, 145 k steps
on top of its lineage) wins **50 %** of 120 matches against the reference scripted commander and
**54 %** against the "raider" scripted style. Every evaluation is in `mv_eval_vs_scripted`, and the
reasoning behind each run is in [`training/runs/LINEAGE.md`](training/runs/LINEAGE.md).

## Running it

Training needs a headless build of the (private) game, so the pipeline cannot be run end to end from this
repository. The tooling, configs, schema and data are complete. To inspect the data, load the Parquet
files with pandas/pyarrow, or restore them into Postgres with the schema in [`training/sql/`](training/sql/).

## License

- Code (`training/`, `unity/`, `scripts/`): [PolyForm Noncommercial 1.0.0](LICENSE)
- Data, models and documentation (`data/`, `models/`, `docs/`, the Hugging Face dataset): [CC BY-NC 4.0](LICENSE-DATA)

Commercial use is not permitted. © 2026 Berat Furkan Koçak.
