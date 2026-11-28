# RL & Telemetry Design — Stage 1 (AI opponent) → Stage 2 (multiplayer + ranked)

**Status:** implemented and verified 2026-09-21 — everything needed to start training exists and has been
exercised end to end, **but no training has been run yet**. §13 maps every decision below to the file
that implements it and records what was measured. Where implementation proved a statement here
imprecise, the section says so in a dated **Correction** note rather than being silently rewritten.
**Date of decisions:** 2026-09-20 (§1–7); revised 2026-09-21 (§8 map generalisation, §9 change
detection, §10 interruptible training; `map_id` split out of the ruleset hash; commit-id
versioning replaced by content hashes).
**Read first:** `ARCHITECTURE.md` (the game), `TODO.md` (what is in flight).

This document records **decisions and the reasoning behind them**, not instructions. The
reasoning is the part that rots first — in three months the *what* will be obvious from the
code and the *why* will not. Every section therefore ends with the alternatives that were
rejected and why, so a future change is a re-argument rather than a rediscovery.

---

## 0. The two stages

| Stage | Goal | What it produces |
|---|---|---|
| **1** | A skilled AI commander, trained by self-play | A policy, an Elo ladder of checkpoints, and a telemetry pipeline |
| **2** | Human multiplayer + ranked, feeding back into the AI | Human match data → offline RL / behaviour cloning; the same Elo system rates humans and bots |

The pipeline built in Stage 1 is the pipeline Stage 2 needs. The event schema that logs a
bot-vs-bot training match is the schema that logs a ranked human match. That is deliberate,
and is the main reason the logging design is specified before the training design is built.

---

## 1. What the existing codebase already gives us

These are load-bearing. They are why commander-level RL is cheap for this project.

| Existing system | Role in RL |
|---|---|
| `CommandBus` + `AIAttackCommand` / `MoveFormationCommand` | The policy issues the **player's own orders**. No privileged AI path, no parallel gameplay code. A policy drops in exactly where `UtilityAIController` sits. |
| `AIArmy` + `ArmyRegistry` | The **unit of decision** already exists, with cheap aggregates (`Center`, `Count`, `HealthFraction`, `AnyInCombat`). This is the entity list the policy observes. |
| `HexCoord.Directions[6]`, `HexGrid` | The discrete action substrate. `ARCHITECTURE.md` already states the hex layer exists partly to collapse movement to six neighbours. |
| `UnitType` capability flags (`repelsCharge`, `chargeSpeedMultiplier`, `bombard*`) | The basis of **capability-based observation** — the single most important mechanism for not invalidating old training when a unit type is added (see §6). |
| `BattleOutcome.Decided`, `CaptureZoneRegistry`, `TeamWallet` | Every input the reward function needs is already computed by the game. |
| `UtilityAIController` | The **teacher** for behaviour cloning. A non-random starting policy removes the brutal early-exploration phase. |

---

## 2. Constraints found in the codebase (these shaped every decision below)

### 2.1 Global static state ⇒ one match per process

`HexGrid.Instance`, `UnitRegistry`, `TeamRegistry`, `ArmyRegistry`, `CaptureZoneRegistry`,
`UnitSpatialGrid`, `BattleEconomy.Instance` and `BattleEvents` are all static singletons.
Running N simultaneous matches **in one scene is not possible** without threading a
`MatchContext` through all of them — a large refactor of the hottest paths in the game.

**Decision: N processes, one arena each.** Headless players, `-batchmode -nographics`.
Zero refactor, crash isolation, and *better* CPU utilisation: Unity's main loop is
single-threaded, so 10 arenas in one process would contend for one core while 10 processes
use 10. The ML-Agents `--num-envs` flag does this natively.

### 2.2 The simulation is not deterministic

PhysX depenetration, NavMesh queries, `Time.deltaTime`-driven movement, and `GetInstanceID()`
tie-breaks (already flagged in `ARCHITECTURE.md`). Consequences:

- **Cannot replay a match from (seed, action log).** Therefore observations and rewards must
  be **logged explicitly**, not reconstructed. This is why §4 has a trajectory store at all.
- **Stage 2 must be server-authoritative, not lockstep.** Recorded here because it ripples
  through all netcode design. Orders stay small either way — this does not cost bandwidth.

### 2.3 The decision clock must be tick-based

`UtilityAIController` uses `Time.time + decisionInterval`. Under `timeScale = 15` that
silently changes the agent's effective reaction rate, so a policy trained fast would behave
differently at 1x. **Decisions must fire every N `FixedUpdate`s.**

### 2.4 Headless cost traps

Must be hard-disabled by a `TrainingProfile` component: IMGUI health bars (~6 ms/frame at 92
units, measured), DOTween selection tweens, `Animator`, pooled `AudioSource`s, fog/visibility
shaders, minimap `RenderTexture`, terrain detail billboards. Also set
`Application.runInBackground = true`, or the play loop stalls while the editor is unfocused.

> **Fog of war is NOT a view cost (2026-09-27, task X).** Only the fog *drawing* is stripped headless; the
> VisibilitySystem's *spotting* keeps running (ticked by the runner once per decision) because the commander must
> observe only what its side has spotted. Bushes and unit concealment are gameplay and stay. See §3.3.

---

## 3. Decision — RL formulation

> **Hierarchical, entity-centric, shared-weight per-army policy. Behaviour cloning from the
> Utility AI, then self-play with an opponent pool. MA-POCA preferred over PPO.**

### 3.1 Control armies, not units

The policy commands `AIArmy` objects; `UnitController` keeps doing all micro (formations,
melee latching, body separation, NavMesh steering). This collapses the action space from
~10^300 to something learnable, and it means **the RL layer inherits every combat fix already
made** instead of having to relearn them.

### 3.2 Action space — factored, three heads

| Head | Space | Note |
|---|---|---|
| Action type | ~6 discrete: `Hold, Advance, Attack, Retreat, Capture, Purchase` | **Append only, never insert** — see §6 rule 1 |
| Target hex | 61 cells — a **relative** hex disc of radius 4 around the army | Relative, so it transfers across maps |
| Formation shape | ~4 discrete (line / column / wide / square) | Already parameterised in `FormationCalculator.CalculateColumns` |

The same network runs once per own army with **shared weights**, so it is permutation-
invariant and works with any number of armies on any map with no architecture change.

> **Consequence (spelled out 2026-10-01):** "one brain" means one set of weights, not one decision. Every army decides
> on its own, at the same moment, from its own relative view; MA-POCA's centralised critic and the shared team reward
> make each army play for the team, but coordination can only come from what an army OBSERVES of its teammates —
> shared team sight and, since 01.10, their orders in force (§3.3). A true central commander (one decision per side,
> per-army pointer heads) is the Stage-2 option once training moves off mlagents-learn.

Illegal target hexes are masked (`WriteDiscreteActionMask`). This is not optional — without
masking, most of the action space is invalid and exploration wastes itself on it.

### 3.3 Observation — egocentric entity list

Fed to a DeepSet / attention encoder (`BufferSensor` in ML-Agents provides this natively):

- **self army**: `[count, healthFrac, inCombat, ticksSinceOrder, lastAction, …]`
- **each visible army** (own + enemy): `[relative hex offset (q,r), count, healthFrac, capability stat vector]`
- **each zone**: `[relative offset, owner, progress, contested]`
- **global**: `[wallet, income, unitCountRatio, remainingTime]`
- **local terrain**: radius-4 hex window of `[walkable, heightDelta, cover, fog]`

> **As implemented (task X, 2026-09-27): "visible" means SPOTTED.** Until then the environment was all-seeing. Now enemy
> armies are built from spotted units only, plus a 30 s memory of armies seen recently (`seen_age` in the army entity's
> first reserved slot); enemy occupancy and zone presence count spotted units only; team-wide strength/count stay exact
> (public on the HUD). The reward and critic remain fully informed. `RLTrainingSettings.fogOfWar` (hashed) turns it off
> for a no-fog warm-up stage.

> **Decision 2026-09-28 — time-limit tiebreak reward.** A match the clock ends and the tiebreak decides on ARMY VALUE or
> DAMAGE pays ±`timeoutTiebreakReward` (0.2), not ±1; zones / capture progress at the clock, all zones held and army
> destroyed still pay ±1. A full win for out-lasting the clock with the bigger army taught commander_006 to hold
> (46% → 94% in 30 min). Record of all training decisions: `training/runs/DECISIONS.md`.

> **As implemented (2026-09-28): the terrain window finally has `cover`.** Until then each disc hex carried only
> `walkable, height_delta, occupancy_balance` — the policy could be hidden by a bush but had no input telling it where
> bushes were, so hiding, ambush and flanking from cover were unlearnable. Now a 4th feature, `bush_cover` (share of
> the hex under a `BushVolume`, precomputed once per process by `MapAnalysis`, 0 when fog is off), plus
> `self_concealed_frac` in the first reserved vector slot (`CommanderObsLayout.SelfConcealedSlot`). Shape 239 → 300.
> Per-cell `fog` is still not observed. The scripted teacher never uses bushes, so that behaviour must come from RL.
> Measured on the level: 267 bush boxes (6,135 m²) → 30 of 686 hexes with cover (sampled 6,360 m²).

> **As implemented (2026-10-01): teammates' orders are observed.** Each FRIENDLY army entity carries that teammate's
> order in force — move/attack/retreat one-hot plus its target (dq, dr, dist from the observer) — in reserved slots
> 17–22 (`CommanderObsLayout.ArmyOrderSlot`); enemy entities keep zeros (fog of war). This is the only coordination
> channel between the per-army decisions of §3.1 (shared sight was already there): without it every army reads the same
> situation and picks the same thing, so bait-and-flank or "support the army already going there" are unlearnable.
> Shape unchanged, new obs_hash → commander_011 initialised from commander_010. A central commander and sequential
> per-tick decisions were considered and not taken (cost/benefit in `training/runs/DECISIONS.md`, 01.10).

> **HOLD stays an action (2026-09-28).** "Hold" = carry on with the order in force; for an idle army it means "stand
> here". Masking it for idle armies was considered and rejected: holding a zone, waiting in a bush and waiting to
> flank are all deliberate stands. See `training/runs/DECISIONS.md`.

`remainingTime` is a **hard requirement**, not a nicety: with a time limit, a state's value
genuinely differs at tick 100 versus tick 890 (hold vs all-in). Omitting it makes the
environment non-Markovian and the critic cannot be correct.

### 3.4 Why MA-POCA over plain PPO

Armies **die mid-episode** and reinforcements spawn new ones, so the agent set varies
continuously. MA-POCA (centralised critic over team state, per-agent actor) was designed for
exactly that case — agents added and removed during an episode. Plain PPO with a shared team
reward works, but has much noisier credit assignment across a varying agent set.

Test both; the environment code is identical either way.

### 3.5 Training curriculum

1. **BC / GAIL from `UtilityAIController`** — a few hundred scripted-vs-scripted matches.
   Removes the phase where random commanders never reach a zone.
2. **Self-play** on 2 armies/side, 1–2 zones, short episodes (~2 min), small map.
3. **Scale up** army counts, zone counts, unit variety, episode length, full map.
4. **Opponent pool** — sample frozen past checkpoints, not only the latest. Prevents strategy
   collapse and cycling. Elo over checkpoints **is** the Stage 2 ranked system, already built.

Short early episodes are the strongest practical anti-stall measure: they guarantee decisive
terminations while both policies are still bad.

> **As operated (28.09).** Step 1's demonstrations must cover the stages the policy actually trains on: `record-demos`
> deals its players round-robin to the curriculum stages (read from `commander.yaml`), so half the demos are short
> one-zone games. A run is judged on its CURRENT stage (`evaluate --stage N`); the full-game held-out evaluation only
> becomes meaningful once the curriculum has reached it (~6M steps). Skipping steps 1–2 after a large game change
> (commander_003/004: an old policy dropped into three-zone fog games) failed, and so did cloning full-game demos
> for a policy playing one-zone games (commander_005).

> **Specialist teachers (02.10).** The scripted commander now has STYLES (`ScriptedStyle`): Rush (the original) and
> BaitAndFlank (one army baits the zone, the others wait beside it in cover and strike together). A style is only
> cloned after it beats the existing teacher in scripted-vs-scripted games (`rl duel`; BaitAndFlank 58–42 vs Rush at
> stage 1). Each scripted side rolls its style per match (`scriptedStyleWeights`) for both the demonstrations and the
> scripted opponent — so the policy also learns to FACE the manoeuvre; eval and canary stay Rush. Intended for the
> early stages: later stages should run on self-play with cloning faded out. Evidence: `training/runs/DECISIONS.md`.

> **Step 1 had a data bug until 28.09 — ML-Agents demos are one step late.** The DemonstrationRecorder stores each
> observation with the action decided at the PREVIOUS step (`Agent.SendInfoToBrain` records `StoredActions` before
> `DecideAction`), and mlagents' loader keeps that pairing. Cloning therefore taught "repeat your last order"; a fresh
> army's last order is HOLD, so every cloning run (commander_004–008) learned never to start walking and lost every
> evaluation — while the imitation loss looked fine, because a one-step shift barely changes the label mix.
> `training/rl/demo_fix.py` re-pairs each step with the next record's action (per file, never across an episode
> end) inside `rl.mlagents_entry`; `record-demos` / `doctor` check that match-start labels are MOVE. Lesson for the
> write-up: **validate a demonstration set by what the teacher did at specific moments, not by aggregate loss.**
> Cloning also stays at constant strength on every resume (`train --no-bc` ends it) and the entropy bonus is 0.01 —
> both chosen before the bug was found, kept provisionally. Evidence: `training/runs/DECISIONS.md`.

### 3.6 Throughput arithmetic (for expectation-setting)

A match is ~5–8 min real time. At `timeScale ≈ 15` with view systems off → ~25–35 s/match.
8 processes → **~900–1100 matches/hour**, ~20k/day. At ~600 decisions/match, the low-millions
of decisions PPO needs on an action space this small is days, not months.

**PhysX melee depenetration is the throughput ceiling, not the policy.** Keep training army
counts modest (2–4/side) and rely on the scale-invariant encoding to generalise upward.

### 3.7 Framework: ML-Agents, with an exit

`com.unity.ml-agents` — free, Apache 2.0, no account, runs locally. Chosen for four things
that would otherwise cost a month: headless multi-env launching, self-play with built-in Elo,
curriculum via environment parameters, and a fixed-interval `DecisionRequester`. `BufferSensor`
(variable-length entity input with attention) and discrete action masking cover the two
non-obvious requirements of §3.2–3.3 natively.

**Transparency** (required — this feeds a university project): TensorBoard by default
(reward, episode length, policy/value loss, entropy, **Elo**); `results/<run_id>/` holds ONNX
checkpoints, the fully-resolved config YAML and `training_status.json`; optional Weights &
Biases. The trainer is readable Python. Citable as Juliani et al., *"Unity: A General Platform
for Intelligent Agents"*, arXiv 2018.

**Known limitations, accepted:**

| Limitation | Impact |
|---|---|
| Version compatibility (Unity ↔ package ↔ `mlagents` ↔ PyTorch) | **High friction, guaranteed.** Pin exact versions; budget half a day |
| Slow maintenance pace | Stable, but no new features coming |
| Only PPO / SAC / POCA + BC / GAIL | Fine — that is the plan |
| Custom architectures need forking the trainer | Low, given `BufferSensor` |
| Self-play is 2-player symmetric; its "league" is a naive snapshot pool, not PFSP | May outgrow |
| No offline RL from an external dataset | **Matters for Stage 2** (training on the human-match Parquet corpus) |
| gRPC round-trip per decision step | Negligible at a coarse commander tick |

**The exit, if needed:** use `mlagents_envs` (the low-level `UnityEnvironment` API) as pure
transport, wrap as Gym/PettingZoo, and train with CleanRL / SB3 / RLlib. **All Unity-side work
is preserved** — sensors, action masking, `MatchRunner`, `TrainingProfile`. That is what makes
starting with stock ML-Agents a cheap bet rather than a commitment.

---

## 4. Decision — storage

> **Three tiers, because they have opposite access patterns. Postgres + JSONB now,
> ClickHouse for telemetry when it hurts. Parquet for trajectories, unchanged forever.**

### 4.1 The tiers

| Tier | Contents | Store | Why |
|---|---|---|---|
| **Operational** | accounts, matchmaking, Elo, ladder, match results | **Postgres** | Genuinely relational, transactional, tiny (~5 GB/yr at 5k DAU). Correct at any scale we will reach |
| **Telemetry** | per-match event streams | **Postgres + JSONB now → ClickHouse later** | ~25M rows/day at 5k DAU. A row store is the wrong shape for that eventually |
| **Training** | obs / action / reward tensors | **Parquet on disk → object storage** | Written once, read as whole columns, never queried by key. A database adds latency and buys nothing |

### 4.2 The agreed migration path

1. **Now (one machine):** Postgres for operational + telemetry; Parquet files on local disk
   for trajectories. Simple, one engine to run.
2. **Growing:** partition `match_event` by month (native declarative partitioning). Age cold
   partitions out to Parquet and query them with **DuckDB** (reads Parquet directly, single
   binary, no server). This carries a long way.
3. **At scale:** Postgres remains the **system of record** (small, ACID — what ladder and
   accounts need). Telemetry moves to **ClickHouse** (columnar, ~10:1 compression, millions of
   rows/sec ingest, sub-second scans over billions of rows, real SQL).

**Why this is safe to defer:** the event envelope (§5.1) is storage-agnostic. Moving events
Postgres → Parquet → ClickHouse is a **pure ETL job**, not a schema redesign. That was the
explicit design goal.

### 4.3 Rejected alternatives

| Option | Why not |
|---|---|
| **MongoDB** | Second-best at both jobs. JSONB already provides the schema flexibility it is chosen for, and we keep SQL, joins, window functions and transactions. At scale, sharded Mongo loses to ClickHouse on compression, scan speed and cost |
| **ClickHouse from day one** | Not transactional, so it cannot be the system of record anyway; a second engine to operate before there is any data volume to justify it |
| **TimescaleDB** | Reasonable middle step (it *is* Postgres), but lags ClickHouse at scale. Keep as a fallback if the ClickHouse migration looks too heavy |
| **BigQuery / Snowflake** | Good zero-ops option if we end up on GCP/AWS. Per-query cost can surprise; latency is not interactive-fast for dashboards |
| **DynamoDB / Cassandra** | Wrong shape — key-value lookup stores, poor at analytical scans |
| **A database for trajectories** | Adds latency to the hot training loop and provides nothing: the access pattern is whole-column scans of immutable data |

### 4.4 Two things to build in now (painful to retrofit)

- **PII isolation.** Append-only logs make GDPR deletion very hard. Keep all personal data in
  the **Postgres tier only** (deletable), and reference players in the event/Parquet tiers by
  an opaque `player_uuid`. Deleting a user is then one row, not a lake rewrite.
- **Sampling policy for Stage 2.** At thousands of users, do **not** keep full observation
  tensors for every human match. Keep 100% of semantic events (small, high analytical value)
  and full trajectories only for a sampled slice or high-Elo matches. ~50–100x storage
  reduction at almost no training-value cost.

**Deferred, not rejected:** an **Iceberg / Delta** table format over the Parquet files —
schema evolution, ACID appends and time travel enforced by the format rather than by
convention. Overkill today; converting from plain `sim=…/shard-*.parquet` later is a one-time
job, so starting plain costs nothing.

---

## 5. Decision — logging format

> **NDJSON from Unity for semantic events, Parquet for trajectories, a Python ingester
> between. Unity never talks to a database.**

### 5.1 The envelope — freeze this and never change it

```json
{"m":"<match_uuid>","t":4812,"team":"red","e":"zone_flip","v":1,
 "p":{"zone":"B","from":"blue","to":"red","progress_ticks":60}}
```

`m, t, team, e, v` are stable forever. `p` is free-form (→ JSONB, or a ClickHouse JSON column).
New event kinds = new `e` values. New fields = new keys in `p`. Old readers ignore what they
do not know; old rows stay valid. **This envelope is the thing that makes §4.2 a pure ETL.**

### 5.2 Core event taxonomy (keep small; resist additions)

`match_start`, `decision` (army, action, target hex, `obs_ref`), `order_issued`,
`unit_spawned`, `unit_died`, `engagement_start` / `engagement_end`,
`damage_tick` (**aggregated per tick per army pair — never per hit**), `zone_progress`,
`zone_flip`, `purchase`, `economy_tick`, `match_end`.

`obs_ref` is the join key between the two stores: a cheap semantic query in SQL, then pull the
exact tensors from Parquet by row index.

### 5.3 Postgres schema — event-sourced, append-only, never `UPDATE`

```sql
agent_version(id, kind, checkpoint_uri, obs_hash, elo, created_at)
ruleset(rules_hash, sim_hash, values jsonb, created_at)  -- full canonical dump of gameplay data (§9)
map(map_hash, map_id, layout jsonb, created_at)          -- zone/deployment layout; NOT part of the ruleset
match(id, rules_hash, sim_hash, map_hash, seed, started_at, ended_at, tick_count)
match_participant(match_id, team, agent_version_id, loadout jsonb)
match_event(match_id, tick, team, event_type, schema_version, payload jsonb)
match_snapshot(match_id, tick, state jsonb)           -- coarse state every ~5 s
match_outcome(match_id, winner, reason, final_state jsonb)
```

**Why `map` is its own table and not inside `ruleset`** (corrected 2026-09-21): the first
draft hashed `map_id` into the ruleset. Under the "refuse to resume on a ruleset change" rule
(§10), that would have forced a new training run for every map — wrong, because a map is a
*situation the policy must handle*, not a change to the game's rules (§8). Rules block resume;
maps are only recorded per match.

Everything downstream (win rates, opening taxonomies, unit-matchup tables) is a
**materialised view rebuilt from events**. "I want a new statistic" therefore means writing a
view over data already held — not re-running 20,000 matches.

### 5.4 Write path

Unity appends to a buffered `FileStream` on a background thread, flushing ~1 s. **Do not call
`JsonUtility.ToJson` per event on the main thread** — at 15–20x `timeScale` that is GC pressure
on the hottest loop. A small Python ingester tails the files and bulk-loads (`COPY`). This
keeps Unity free of DB drivers and makes local → cloud a connection-string change.

### 5.5 Partitioning for trajectories

```
data/trajectories/rules=<rules_hash>/obs=<obs_hash>/date=2026-09-20/shard-0007.parquet
```

Partitioned by `rules_hash` / `obs_hash` / date so the loader **selects compatible data by path
glob**. This is the mechanism behind §6 rule 5. (`sim_hash` and `map_hash` are columns inside
the shard, not path levels — code changes are frequent and maps are variety, so neither should
fragment the directory tree.)

**Shards are written to a temp file and renamed on close.** Parquet writes its footer last, so a
writer killed mid-shard leaves an unreadable file. See §10.

---

## 6. The five rules that keep old data and old training valid

This is the direct answer to *"a new unit type or a new level must not invalidate the previous
batch."* These are constraints on all future work, not suggestions.

1. **Never serialise or observe enum ordinals.** Log stable string keys or the `UnitType`
   asset GUID. Inserting `Spearman` into `UnitClass` must not silently shift `Artillery` from
   2 to 3 across the entire history. The same applies to the action-type head — **append only**.
2. **Observe capabilities, not identities.** A unit is its stat vector read off `UnitType`
   (`moveSpeed, attackRange, dps, maxHealth, repelsCharge, chargeSpeedMultiplier,
   bombardRange, unitRadius`) — **never a one-hot of `UnitClass`**. A new unit type is then a
   new point in a feature space the policy already understands, and it generalises from
   cavalry/infantry on day one. A one-hot would force an architecture change and invalidate
   every prior checkpoint.
3. **Coordinates are relative.** Egocentric hex offsets and local windows; never absolute
   `(q,r)` or level-specific cell ids. A new map is then a new distribution over terrain
   features, and the policy transfers.
4. **Reward shaping is potential-based** (§7). Retuning weights or adding a term provably
   cannot change the optimal policy, so it cannot invalidate learned behaviour.
5. **Version and filter; never truncate.** Every row carries `sim_hash`, `rules_hash`,
   `obs_hash` and `map_hash` — computed automatically, never bumped by hand (§9). On an
   incompatible change you **tag the boundary** and the dataset loader selects compatible
   shards. No table is ever deleted.

**Architectural corollary:** reserve ~8 unused float slots in the per-entity feature vector
**now**. Filling reserved slots is a checkpoint-compatible change; widening the vector is not.

---

## 7. Decision — reward function

> **Sparse zero-sum terminal reward, plus potential-based shaping. Reward the state, never the
> event.**

### 7.1 Terminal — the only truth

```
R_T = +1 win  |  -1 loss  |  0 draw
```

All three win conditions (capture-all, elimination, timeout-on-zones) collapse into this one
number. The agent should not care *how* it won.

### 7.2 Shaping — all state, all antisymmetric

```
Phi(s) = w_z*Z(s) + w_a*A(s) + w_e*E(s)

Z(s) = (myZones - enemyZones)/N  +  kappa*(myProgress - enemyProgress)/N     kappa ~ 0.15
A(s) = (myArmyValue - enemyArmyValue)/(sum)      armyValue = sum of hpFrac * unitCost
E(s) = (myIncome - enemyIncome)/(sum)

w_z ~ 0.50   w_a ~ 0.30   w_e ~ 0.05

r_t = gamma * Phi(s_next) - Phi(s)
```

Three properties, each load-bearing:

- **Every term is antisymmetric** (`Phi_red = -Phi_blue`), preserving zero-sum and keeping
  self-play balanced. *This is the litmus test for whether a term belongs in Phi at all.*
- **Sum of |w| < 1**, so shaping can never outweigh the terminal ±1. Winning must always dominate.
> **Decision 2026-10-06 — the victory-points race (task AF).** Holding every zone is no longer an instant win: each
> held zone pays its owner 1 point per second and the first side to 100 wins (`BattleWinReason.PointsReached`), so a
> side that lost its flags can still recapture and come back. Φ gains an antisymmetric term
> `w_p * P(s)`, `P(s) = (myPoints - enemyPoints)/target`; to keep Σ|w| (with κ) < 1 the shipped weights are now
> `w_z 0.40, w_a 0.25, w_e 0.03, w_p 0.20` (Σ = 0.94). Both sides' points ÷ target are in reserved vector slots 2–3
> (shape unchanged). Base income back to 0.2/s; each held zone adds base/N (all zones = double).

> **Decision 2026-10-11 — contested flags pay nobody; race to 200; Z counts PAYING zones.** The 60-match evaluation
> of commander_018 (23/60) showed how it loses: 37/37 losses on points, 19 of them "kept its 1 zone, the enemy kept
> 2", 9 never captured anything, captures abandoned at ~half progress, enemy flags almost never contested (0.14
> retakes per loss), and the race decided ~60 s after the first capture — too soon for a comeback. Changes:
> (1) a held zone pays only while NO enemy unit is inside (`CaptureZone.IsScoring`; any intruder, one unit is
> enough — holding means garrisoning); (2) target 100 → 200, training clock 300 → 600 s; (3) Z(s) counts the zones
> PAYING each side, so contesting an enemy flag raises Φ before any bar fills and a retake is worth twice a neutral
> capture — still a state, so §7.3 holds (tests `PayingZones_*`); κ 0.15 → 0.4 (finish captures), wArmy 0.15 →
> 0.10, wPoints 0.30 → 0.22 (Σ|w| with κ = 0.98 < 1). "Pay for retaking" is deliberately NOT an event bonus (§7.6:
> events cycle). (4) The scripted commander garrisons each held flag with its smallest army inside. Each piece has
> an off switch (`BattleOutcome.contestedZonesScore`, `RLTrainingSettings.zoneTermCountsPayingZones` /
> `scriptedGarrisonHeldZones`) and the pre-change files are in `training/revert/20261011-contested-points-race/`.
> A rule change → new run initialised from commander_018; win rates are NOT comparable with earlier evaluations.

- **The partial-progress term `kappa`** removes the 15-second dead zone while a capture bar
  fills — the exact moment the agent is doing the right thing and would otherwise get no
  gradient.

### 7.3 Why this cannot be farmed — the capture-loop question, answered

A naive `OnZoneCaptured += AddReward(+0.1f)` is **reward cycling**: capture B, walk out,
recapture, forever. Potential-based shaping (Ng, Harada & Russell, 1999) kills it *provably* —
around any cycle the terms telescope:

| Transition | Shaping reward |
|---|---|
| Capture B (Phi: 0 → w) | `gamma*w - 0 = +0.999w` |
| Lose B (Phi: w → 0) | `0 - w = -w` |
| **Net over the cycle** | **-0.001w** — strictly unprofitable |

Capturing and **holding** banks `+0.999w` once and keeps the state. The same theorem
guarantees the optimal policy is unchanged, so shaping can only accelerate learning, never
redirect it.

> **The rule that follows, and it is the whole answer: reward the STATE, never the EVENT.**
> "I hold 2 zones" is a state. "I captured a zone" is an event. Events cycle; states cannot.
> Anything worth rewarding must be expressible as a property of the current state.

### 7.4 The implementation gotcha that breaks the theorem

**`Phi(terminal) = 0`, always.** The proof requires the potential of absorbing states to be
zero, so the final step's shaping reward is `0 - Phi(s_T) = -Phi(s_T)`. Get this wrong and a
policy-changing bias leaks in (e.g. an agent that prefers to *end* the episode holding zones
over actually winning). Done right, the whole shaping sum telescopes to `-Phi(s_0)` — a
constant, identical for both sides on a symmetric start. It guides the path and contributes
nothing to the objective. **This is the most common PBRS implementation bug.**

### 7.5 The draw problem — three separate issues

**(a) The timeout rule is already good.** "Most zones wins" means a true draw requires
*exactly equal* zones. Push it further with a **tiebreak cascade** in `BattleOutcome`:

1. more zones held → 2. more accumulated capture progress → 3. higher surviving army value →
4. more damage dealt → 5. only then, a genuine draw.

Costs one comparison chain, makes draws nearly extinct, and gives a gradient at every level.
**Prefer an odd zone count** — 3 zones cannot split evenly.

**(b) Early-training stall is real; shaping is the cure.** With two random policies nearly
every episode times out, so a terminal-only signal gives near-zero gradient and training
genuinely stalls. The shaping potential is not an optimisation here, it is **the bootstrap**.
Reinforced by the short-episode curriculum in §3.5.

**(c) Self-play turtle collapse — the nastiest, and easy to overlook.** Two copies of one
policy can converge on mutual passivity: attacking is risky, a draw is safe. Four
countermeasures, one of which is already built:

- The potential term makes pure passivity never optimal (turtling with 0 zones is strictly
  worse than turtling with 2).
- Opponent-pool sampling — an old aggressive checkpoint punishes turtling.
- Randomised starts, loadouts and maps, so symmetric stalemate is not a stable equilibrium.
- **`DangerZoneController` — the existing battle-royale shrinking ring.** A contracting
  playable area makes mutual passivity physically impossible. The cleanest forcing function
  available, and already written; usable as training-only or as a shipped mechanic.

**No explicit time penalty.** `gamma < 1` already makes winning at tick 200 worth more than at
tick 900 — **discounting is the urgency term**. An added per-step penalty is not
potential-based and risks teaching the agent to end episodes fast by any means.

### 7.6 Never reward

| Tempting | Why it breaks |
|---|---|
| +R per kill | Kill-farming, baiting, ignores objectives |
| +R per damage dealt | Poking, artillery spam, never commits |
| +R for capturing (the event) | The cycling loop of §7.3 |
| +R for proximity / aggression | Suicide charges |
| +R for spending money | Buy-spam regardless of need |

**Known risk in the accepted design:** `w_a` (army value) can breed cowardice — hoarding
troops and never contesting. Two things prevent it: `w_z > w_a`, and the timeout rule itself,
under which hoarding an army with zero zones is a **loss**. The win conditions are doing real
work here.

### 7.7 Validate the reward before spending GPU-days

Write scripted adversaries that deliberately exploit — a **zone cycler** (captures and
abandons on a loop) and a **turtle** (never leaves deployment) — and assert:

```
cumulative_reward(cycler) <= cumulative_reward(passive_holder)
cumulative_reward(turtle)  < cumulative_reward(any_zone_taker)
```

A unit test over the reward function. Catches the whole exploit class *before* training rather
than after a week of watching an agent do something insane. Also a genuinely strong item for
the university write-up — most projects never validate their reward function.

> **Correction (2026-09-21, found while writing these tests).** The two inequalities above are
> not the precise statement, and the second one is not a property of the *shaping* at all.
> What potential-based shaping guarantees is stronger and simpler: the **discounted** return of
> ANY episode is exactly
>
>     G = γ^T · outcome − Φ(s₀)
>
> — every shaping term telescopes away. So a cycler and a holder with the same outcome earn
> exactly the same return (cycling gains *nothing*; the "−0.001w per cycle" in §7.3 is the
> undiscounted per-cycle view of the same fact), and no path can beat another path with the same
> outcome at the same time. Only winning, and winning sooner (γ < 1), pays. The turtle is beaten
> by the **terminal** reward — the time-limit rules hand the win to the side holding zones — not by
> the shaping. Shaping's job is credit assignment (a dense signal while the bar fills), never
> changing what is optimal. The undiscounted cumulative sums written above can even come out
> slightly *favouring* the cycler (by (1−γ)·ΣΦ), which is why the tests assert on the discounted
> return the trainer actually optimises.
>
> Implemented as `Assets/Scripts/RL/Editor/Tests/RewardShapingTests.cs` (8 EditMode tests, all
> passing): path-independence on 200 random Φ paths, cycler ≤ holder, a naive per-capture reward
> IS farmed (documents why §7.3 exists), turtle loses through the terminal, sooner wins are worth
> more, Φ antisymmetry, Φ(terminal)=0, and that the shipped weights keep Σ|w| < 1 and w_z > w_a.
> They run the live formula (`CommanderRewardShaper.Phi` / `EpisodeRewards`), not a copy.

---

## 8. Decision — map generalisation

> **A new level does not mean training from scratch — provided training varies the map from
> early on. Keep one map that is never trained on, and report results on it.**

### 8.1 Why transfer is possible

The policy never sees absolute positions. Zones are entities with **relative** offsets from each
army (§6 rule 3) and terrain arrives as a **local window** around each army (§3.3). On a new map
the policy is not looking at an unfamiliar world; it sees the same kinds of inputs with
different values. "Zone B is 3 hexes north-east of me across a river" means the same thing on
any map.

### 8.2 Why it can still fail

If every training game is played on one map, the policy memorises that map **even with relative
inputs** — it learns "go north-east", because on that map north-east is always where the zones
are. Relative inputs remove the *need* to memorise; they do not *prevent* it. The architecture
permits transfer; only the training distribution can demand it.

### 8.3 Decision: vary the map every episode, from the first self-play phase

No new levels are required for most of this:

- **Randomise `CaptureZone` positions** per episode, among valid NavMesh spots (the same
  footprint-on-NavMesh test `MatchArmySpawner` already uses for formations).
- **Randomise and swap deployment areas** — which painted `DeploymentZones` set each side gets.
- **Mirror / rotate** the layout.
- **Vary the zone count**, keeping it odd (§7.5a).
- Add a second and third real map as they come into existence.

### 8.4 Expected behaviour on a new level

| Training setup | On a new map |
|---|---|
| One fixed map | Plays poorly; needs a real fine-tune |
| Randomised zones and spawns | Plays reasonably immediately; a few hours of `--initialize-from` makes it good |
| Several real maps + randomisation | Often good immediately |

### 8.5 The held-out map

Keep **one map that is never used in training** and report win rate on it. "Win rate on an
unseen map" is among the strongest results an RL project can show, and it is the honest test of
whether §8.3 worked. It is also the regression test for over-fitting: if held-out win rate
falls while training win rate rises, the policy is memorising.

### 8.6 Consequence for versioning

A map is **one of the situations the policy must handle, not a change to the game's rules.**
`map_hash` is therefore recorded per match but never blocks `--resume` (§9, §10). This is why
`map` is a separate table from `ruleset` (§5.3).

---

## 9. Decision — automatic change detection

> **Do not try to decide which changes are "important". Make the response to any change cheap
> enough that every change can be treated as important — then detect changes automatically and
> over-report.**

### 9.1 The problem

The game is actively developed between training sessions. Change cavalry speed on Tuesday,
rebuild, `--resume` Monday's run — and the policy silently continues training on a different
game. Its learned values are now wrong and the curves do not show it. Tracking this by hand
will fail the first time it is forgotten.

### 9.2 The principle: err towards false positives

The response to a detected change is `--initialize-from` — a new run seeded with the old weights
(§10.4). Nothing learned is lost; the only effect is that the change is *recorded* in the run
history. So the two error types are wildly asymmetric:

- **False positive** (a unit's tint changed and was flagged): a new run label. Harmless.
- **False negative** (a real rule change slipped through): the policy trains on a different game
  with nobody knowing. The failure this whole section exists to prevent.

**The detector is designed to be oversensitive.**

### 9.3 Four fingerprints, computed at build time

| Fingerprint | Covers | Blocks `--resume`? |
|---|---|---|
| **`sim_hash`** | Gameplay **code**: source files in the simulation folders (`Core/`, `Combat/`, `Formation/`, `Navigation/`, `Zones/`, `Battle/`, `AI/`, `Hex/`), plus Unity version and `Packages/packages-lock.json` | **Yes** |
| **`rules_hash`** | Gameplay **data**: every serialized field of gameplay ScriptableObjects (`UnitType`, `CavalryChargeSO`, `RulerAuraSO`, `ArmyRoster`, `ArmyCardDefinition`, …) **and of gameplay components on unit prefabs**, plus the relevant ProjectSettings (`TimeManager`, `DynamicsManager`) | **Yes** |
| **`obs_hash`** | The observation layout: feature names and order, as declared by the encoder | **Yes** — and resume is impossible anyway (the input shape changed) |
| **`map_hash`** | Zone positions, deployment zones, terrain, NavMesh data | **No** — logged per match only (§8.6) |

A build step (`IPreprocessBuildWithReport`) computes all four and writes `fingerprint.json` into
the build. The training launcher compares it with the run's recorded fingerprint before resuming
(§10). **No version number is ever bumped by hand.**

> **As implemented (2026-09-21).**
> - The folder list above assumed the layout `ARCHITECTURE.md` describes; on disk most gameplay
>   scripts sit directly in `Assets/Scripts/`. So `sim_hash` covers **every** `.cs` under
>   `Assets/Scripts` except `Editor/`, `UI/`, `RL/Telemetry/` and an explicit list of view-only files
>   (`RLFingerprintBuilder.ViewOnlyScripts`) — include-by-default, exactly as §9.4 argues.
> - `rules_hash` also covers the **level scene's rule components** (BattleOutcome, MatchTimer, economy,
>   HexGrid, capacity, spawner, deployment zones, morale, and rule overrides on zone prefab instances),
>   read from the scene *file* a build contains, plus the **dynamics** half of `RLTrainingSettings`
>   (clock, decision period, match length, zone-randomiser rules) — not the reward weights (§7.3).
> - It is written by the build script itself (`RLBuild`), not a preprocess hook: the same JSON goes to
>   `<build>/fingerprint.json` (launcher) and `<exe>_Data/StreamingAssets/rl_fingerprint.json` (logged
>   with every match). In editor Play mode the runtime asks the editor directly.
> - A fifth hash, **`level_hash`** (scene file + terrain / NavMesh / lighting assets), is part of the
>   build folder name `<sim>-<rules>-<level>` but never blocks a resume. Without it, editing only the
>   map left sim/rules unchanged and the builder reused the old build — silently training on the old map.
> - `map_hash` is computed at runtime from the level's analysed layout (reachable hexes, bases, authored
>   zones) and logged with every match.
> - First real catch (2026-09-21): the level scene was re-saved mid-session and serialised the two new
>   `BattleOutcome` tiebreak fields; the diff reported exactly `scene/BattleOutcome#0 changed`.

### 9.4 Include by default; exclude explicitly

Hash **all** serialized fields of gameplay types and exclude only view-only ones — anything under
`View/`, `UI/`, `Editor/`, or marked `[NotRuleset]`. The opposite design (opt-in tagging with a
`[RulesetField]` attribute) fails silently the first time a new field is added without the tag —
the exact false negative of §9.2.

The codebase already shows why this matters. `TODO.md` records that **`UnitType.maxHealth` is
dead data — `Health` serialises its own `maxHealth` on the prefab.** A detector that hashed only
`UnitType` assets would miss every health change. Hashing gameplay components on prefabs catches
it.

### 9.5 Content hashes, not commit ids

The first draft said "git sha". This project uses **Plastic SCM**, not git — and more
importantly, a commit id misses **uncommitted edits**, which are precisely the "tweaked it,
rebuilt, resumed" changes that matter most. Hashing file contents works with any version control
and catches everything on disk.

**Longer term:** split the simulation code into its own assembly (a `Game.Sim` asmdef, separate
from `Game.View`). `sim_hash` then becomes "hash of that assembly's source", and editing a
health-bar script cannot trigger it.

### 9.6 Show what changed, not just that something did

A bare hash mismatch says only "something changed". Alongside each hash, store the **full
canonical dump of values** (the `ruleset.values` jsonb column, §5.3). The launcher can then show:

```
Rules changed since run "league_v3":
  Cavalry.moveSpeed          12.0 → 14.0
  CaptureZone.captureTicks   60   → 48
Start new run initialized from league_v3? [y/N]
```

The only decision left to a human is whether to proceed. The same diff doubles as an automatic
changelog for the write-up ("between runs 4 and 5, cavalry speed +17%").

### 9.7 Behavioural canary — for what hashing cannot see

Some changes alter behaviour without touching any hashed file: a Unity upgrade changing PhysX, a
NavMesh package update, a gameplay change in a folder nobody listed. For those:

- On every training build, run a **fixed suite of ~20 Utility-AI-vs-Utility-AI matches**.
- Record average match length, casualties, win rate by side, cavalry charge damage.
- Compare against the previous build.

The sim is non-deterministic (§2.2), so compare **ranges with a tolerance**, not exact values.
Drift beyond tolerance means *the game plays differently* even though every hash matched.

### 9.8 The resulting rule

| Situation | Launcher does |
|---|---|
| All fingerprints match | `--resume` |
| Only `map_hash` differs | `--resume` (maps are variety, §8) |
| `sim_hash` or `rules_hash` differs | Shows the diff (§9.6), proposes a new run with `--initialize-from` |
| `obs_hash` differs | New run; `--initialize-from` works only if the §6 padding slots absorbed the change |

> **Curriculum under `--initialize-from` (fixed 2026-09-27).** A new run starts at step 0, so the launcher shifts every
> progress threshold down by the lineage's steps. A lesson already passed also needs `min_lesson_length: 0` — with the
> authored 100 it was replayed for ~100 matches at the start of every new run (a whole 20-min session of beginner games).
> Lessons are never deleted: mlagents restores the lesson INDEX on `--resume`.
| Canary drift, hashes match | Warns: an unhashed dependency changed |

---

## 10. Decision — interruptible, checkpoint-based training

> **Training happens in sessions of a couple of hours, not in one uninterrupted run. Every
> component must tolerate being stopped at any moment, and every session must end with a
> graceful stop.**

### 10.1 Why this was missing

The first draft treated checkpoints only as outputs (ONNX files for the write-up) and assumed a
run continues uninterrupted until done. The actual schedule is a few hours at a time, around
shutdowns, sleep and other use of the machine.

### 10.2 What already works in our favour

- **PPO / POCA are on-policy.** They discard their experience buffer after every update anyway,
  so an interruption loses at most one batch. An off-policy method (SAC, DQN) keeps a replay
  buffer of millions of transitions that would itself need checkpointing. *This is an additional
  argument for the §3.4 algorithm choice.*
- **Postgres has a write-ahead log** — a shutdown mid-write does not corrupt it.
- **Logs are append-only** — nothing is ever half-updated.
- **`agent_version`** (§5.3) is already the durable home for checkpoints and Elo.

### 10.3 What ML-Agents provides

- **`--resume`** continues a run from its latest checkpoint. The step count carries on, so
  TensorBoard shows one continuous curve across sessions — useful for the write-up.
- **`.pt` vs `.onnx`:** only `.pt` holds full training state (weights, optimiser, normaliser).
  `.onnx` is inference-only; **you cannot resume from it.** Easy to confuse.
- **`checkpoint_interval`** (default 500k steps) and **`keep_checkpoints`** (default 5). Tune
  the interval to **~10–15 minutes of wall time** once throughput is measured, so a hard crash
  loses at most that.
- **Ctrl+C saves a final checkpoint.** Closing the terminal window, logging off, a Windows Update
  restart or a power cut **do not.** Most of §10.5 follows from that difference.
- **`--initialize-from=<old_run>`** starts a *new* run seeded with an old run's weights — the
  response to every detected change in §9. It carries **only** the weights (step 0, Elo = initial_elo,
  curriculum at lesson 0), so the launcher records a `lineage` block in the new `run.json` and uses it
  to keep curriculum thresholds on the global step, start Elo at the parent's final rating, report a
  global step count, and skip behaviour cloning (BC is for random weights only). See `rl/runs.py`.
  > **Branching from an EARLIER checkpoint (28.09).** `--initialize-from` only loads a run's latest checkpoint, and
  > rolling checkpoints are deleted after ~5 intervals. `train --from-checkpoint RUN@STEP` finds that `.pt` in
  > `results/` or in a backup zip, copies it into the new run's folder and sets it as the behaviour's `init_path` for
  > the first session (lineage records the parent step and Elo). Used to discard a session that made the policy worse.
- **Keep `max_steps` fixed for the life of a run.** The learning-rate schedule decays against it;
  changing it between sessions makes the schedule jump.

### 10.4 Failure modes and fixes

| Component | What goes wrong | Fix |
|---|---|---|
| **Trainer** | Hard kill loses everything since the last checkpoint | Short `checkpoint_interval`; always stop gracefully (§10.5) |
| **Headless Unity envs** | A hard-killed trainer can leave orphaned `.exe`s burning CPU | Launcher kills stray players on start |
| **NDJSON match logs** | A killed match leaves a file with no `match_end`, possibly a truncated last line | Write to `.tmp`, rename on match end; ingester skips `.tmp` and tolerates a truncated last line |
| **Parquet shards** | Footer is written at close — a killed writer leaves an **unreadable file** | Temp file + rename. **Mandatory** |
| **Ingester** | Crash mid-load, then re-run → duplicates | One transaction per match, `ON CONFLICT DO NOTHING` on `match_id`, move file to `ingested/` after commit |
| **Incomplete matches** | Would distort win rates and training data | Tag `aborted`, keep, exclude in views — same "tag, don't delete" rule as §6 |
| **Opponent pool** | May **not** survive `--resume` in ML-Agents (unverified — §12) | Own the pool: snapshot files + `agent_version` rows with Elo |
| **Sleep / hibernate** | Clock jump on wake may trip gRPC timeouts and kill the trainer | Keep the machine awake during sessions; treat a crash as routine and resume |
| **Game changed between sessions** | Policy silently trains on a different game | §9 fingerprints; launcher refuses `--resume` on a rules/sim mismatch |
| **Disk failure** | Every run lost | Periodically copy `results/` checkpoints (MBs) to an external drive or cloud |

### 10.5 The session model

One command: **"train for N hours."** A small launcher that:

1. **Kills** any orphaned headless players.
2. **Reads** the build's `fingerprint.json` and compares with the run's (§9.8). On a rules/sim
   mismatch it shows the diff and offers a new run with `--initialize-from`; it never silently
   resumes.
3. **Launches** `mlagents-learn --resume` against the run's **pinned build**.
4. **Checkpoints periodically throughout the session** (§10.8) — not only at the end.
5. After N hours, sends a **graceful** interrupt so a final checkpoint is written — instead of
   the human closing the window.
6. **Records** a `training_session` row (§10.7).

#### 10.5.1 Two layers: the launcher decides, Claude only talks to it

| Layer | Responsibility |
|---|---|
| **Launcher** (script) | All detection and decisions: fingerprints, orphans, resume vs new run, checkpoint cadence, graceful stop, session accounting |
| **Claude** | Conversational front-end: starts the launcher, relays its one question, reads status, summarises |

The logic lives in the script, **never in Claude**, for two reasons:

- **Training must not depend on a chat staying open.** A session lasts hours; a Claude session
  can be closed or its context compacted. The launcher runs as its **own detached process** —
  Claude starts it and reads its status file, nothing more.
- **Identical behaviour without Claude.** `train --hours 2` in a plain terminal does exactly the
  same thing.

A future Claude session knows none of this unaided, so implementation step 8 (§11) adds a small
**`/train` project skill**: where the launcher lives, how to start it detached, where its status
file is, and the phrases below.

#### 10.5.2 The user-facing contract

| The user says | What happens |
|---|---|
| *"train for 2 hours"* | Full auto-detection (§10.5.3) |
| *"status"* / *"how's training going?"* | Current run, step, Elo, time remaining, age of last checkpoint |
| *"stop training"* | Graceful stop → final checkpoint written |
| *"start a fresh run from scratch"* | Explicit override: new run, random weights |
| *"evaluate the latest model on the held-out map"* | N matches on the unseen map (§8.5), reports win rate |
| *"what changed since the last run?"* | Fingerprint diff (§9.6) without training |

#### 10.5.3 What "train for N hours" decides on its own

| Situation found | Action | Asks the user? |
|---|---|---|
| No runs exist yet | Create the first run (from the behaviour-cloned Utility AI once it exists, §3.5) | No |
| A run exists, every fingerprint matches | `--resume` | No |
| Only `map_hash` / map pool changed | `--resume` (maps are variety, §8.6) | No |
| **`sim_hash` or `rules_hash` changed** | Show the diff, propose a **new run initialized from** the last | **Yes — one confirmation** |
| `obs_hash` changed | New run; reuse old weights only if the §6 padding slots absorbed the change | Yes |
| Previous session crashed | Resume from last checkpoint, report how much was lost | No |
| Orphaned headless players running | Kill them first | No |
| Canary drift, hashes match (§9.7) | Warn, then proceed | No — warning only |

**Why the one confirmation exists.** Creating the new run silently would be *safe* — nothing
learned is lost. It asks anyway because the diff is the moment a human can catch a mistake:

```
Rules changed since run "league_v3":
  Cavalry.moveSpeed          12.0 → 14.0
  Health.maxHealth (Archer)  80   → 8
Start new run "league_v4" initialized from league_v3? [y/N]
```

The second line is presumably a typo — and this prompt is the last chance to notice it before
two hours are spent learning a game where archers die in one hit.

**"New run" never means "from scratch" unless explicitly asked.** The default for a new run is
`--initialize-from` the most recent compatible run; random weights throw away everything learned.
From-scratch happens only on explicit request, or when the observation layout changed beyond what
the old network can load.

**Vocabulary.** A **run** is one continuous learning curve on one version of the game; new runs
happen when the *game* changes. A **session** is one sitting at the machine; new sessions happen
every time and are invisible to the user.

#### 10.5.4 What the user sees

On start:
```
Resuming run league_v3 (session 12) — fingerprints match.
Step 4,210,000 · Elo 1284 · last checkpoint 3h ago (graceful)
Training for 2h, 8 envs. Will stop gracefully at 16:42.
```

On finish:
```
Session 12 complete (graceful). 1h58m · +1.9M steps · Elo 1284 → 1311
Checkpoints this session: 9 · final: league_v3/step_6110000.pt
Total for this run: 23h40m over 12 sessions, 1 crash.
```

#### 10.5.5 Caveats the user should know

- **Keep the machine awake during a session** — sleep can kill the trainer (§10.4). The launcher
  holds a wake lock while running; the Claude desktop app also has a keep-awake setting. If the
  machine sleeps anyway, the next "train for N hours" resumes from the last checkpoint and says
  how much was lost.
- **Closing the laptop mid-session is survivable, not free** — up to one checkpoint interval
  (~10–15 min) is lost. "Stop training" first costs nothing.

### 10.6 Immutable training builds

Every training build is stored as `builds/<sim_hash>-<rules_hash>/` and **never overwritten.** A
run always resumes against its own build. Building a new version of the game never disturbs a
run in progress; it simply becomes available for the next `--initialize-from`.

### 10.7 Session accounting

```sql
training_session(run_id, session_no, started_at, ended_at,
                 step_start, step_end, stop_reason, sim_hash, rules_hash)
-- stop_reason: graceful | crash | timeout
```

Beyond debugging, this lets the write-up state compute honestly — e.g. "34 hours over 17
sessions, 2 crashes, 3 rules boundaries". Most projects cannot report that.

### 10.8 Checkpoint cadence within a session

**Checkpoints are written continuously during a session, not only at the end.** A 2-hour session
produces roughly 8–12 of them plus a final one. Three kinds, each with its own job:

| Kind | When | Kept | Purpose |
|---|---|---|---|
| **Rolling** (`.pt`, full training state) | Every `checkpoint_interval` — target **~10–15 min wall time** | Last `keep_checkpoints` (~5), older ones deleted | Crash recovery. Bounds the loss from a hard kill |
| **Final** (`.pt`) | On graceful stop (Ctrl+C / timer) | Always, as the latest | Next session's `--resume` point. Loss = zero |
| **Pool snapshot** (`.onnx` + `agent_version` row) | Coarser — e.g. every ~1M steps or on Elo gain | **Forever** | Opponent pool (§3.5), Elo history, held-out evaluation, the write-up's model lineage |

Rolling checkpoints are disposable insurance; pool snapshots are the permanent record. Keeping
every rolling checkpoint forever would be pointless (they differ by minutes); keeping only the
last few would lose the model lineage. Hence two cadences.

**The interval is set in steps, but chosen in minutes.** ML-Agents measures
`checkpoint_interval` in environment steps; what matters to a human is wall time. Steps per
minute are unknown until throughput is measured (§3.6 estimates ~1.8M steps/hour, which would
make the 500k default ≈ every 17 min — close to target, but unverified). The launcher should
**measure** steps/minute over the first few minutes of a session and warn if the configured
interval implies more than ~15 min between checkpoints.

**Checkpoint cost is negligible.** The network is small (MBs); writing it takes well under a
second and does not meaningfully pause training. There is no reason to checkpoint rarely.

**Logs are durable continuously as well.** NDJSON match logs flush every ~1 s and are finalised
per match (§5.4); Parquet shards are finalised per shard (§5.5). A crash loses at most the matches
in flight — never earlier data.

> **As implemented (2026-09-22) — off-machine backups and supervisor hardening.**
> - `rl/backup.py`: after ingest, every session writes one zip (`results/`, `pool/`, `runs/`, `config/`,
>   `data/`, `pg_dump -Fc`, manifest) to `backup_dir` from `local.json` (a Google Drive for desktop folder),
>   keeping the newest `backup_keep` (10). Staged under `state/`, copied as `.partial`, then renamed, so
>   Drive never uploads a half-written zip. `rl backup` / `rl restore [zip] [--force]` do it by hand;
>   restore refuses to overwrite existing runs, checkpoints or DB rows without `--force`. Builds and demos
>   are deliberately excluded (reproducible). A backup failure is a status warning, never a failed session.
> - `checkpoint_interval` lowered 150k → 20k: the measured throughput (~1.3–2.3k steps/min on 4 CPU envs)
>   made 150k ≈ 1.5–2 h between checkpoints.
> - `Status.set` retries the `status.json` replace and never raises: on Windows the replace fails
>   (WinError 5) while any reader holds the file open. That exception killed session 2 of commander_001;
>   the orphaned trainer then blocked on its unread stdout pipe. `mlagents_entry` now interrupts the trainer
>   *before* printing, so a dead supervisor pipe can no longer swallow a stop request.

---

## 11. Implementation sequencing

| # | Task | Why in this position |
|---|---|---|
| 1 | Time limit + **tiebreak cascade** in `BattleOutcome` (§7.5a) | Already in flight; defines the episode end everything else needs |
| 2 | `MatchRunner` — start/reset a match without a scene reload; **randomised zones and spawns** (§8.3) | Every later step needs episodes; map variety must exist from the first self-play phase |
| 3 | `TrainingProfile` — disable HUD, IMGUI bars, DOTween, `Animator`, audio, fog, minimap, terrain details; tick-based decision clock | Throughput; `timeScale`-invariant behaviour |
| 4 | `MatchLogger` — NDJSON envelope + core taxonomy (§5), temp-file + rename | **Start collecting Utility-AI-vs-Utility-AI immediately — that is the BC dataset** |
| 5 | Postgres + idempotent ingester + first materialised views | Validate the schema on real data before scaling |
| 6 | **Fingerprint build step** (§9.3–9.6) + canary suite (§9.7) | Must exist before the first training run, or the first run has no provenance |
| 7 | Obs/action encoder (`ArmyObservation`, `CommanderAction` → `CommandBus`) | The environment interface |
| 8 | ML-Agents integration, headless build, **session launcher** (§10.5) + **`/train` skill** (§10.5.1) | Throughput + interruptible training + a working "train for 2 hours" in any future Claude session |
| 9 | Reward-exploit unit tests (§7.7) | Before any long run |
| 10 | BC from Utility AI → self-play → opponent pool + Elo; held-out map evaluation (§8.5) | Training |

Steps 1–6 are worth doing regardless of the final algorithm, and step 4 starts paying off the
day it ships.

---

## 12. Open questions

- **Commander tick rate.** ~1–2 Hz assumed (≈600 decisions per 8-minute match, gamma ≈ 0.999).
  Not yet measured against how fast the game actually demands reactions. Candidate experiment (28.09): 1 s → 2–3 s,
  for better credit per order (a move reaches ≤ 4 hexes; HOLD only continues it) and fewer orders to replicate.
- **PPO vs MA-POCA** — decided in favour of POCA on reasoning (§3.4), not yet on evidence.
- **Reward weights** `w_z / w_a / w_e / kappa` are first-pass values. Tune with §7.7 as the guard.
- **Whether the shrinking ring ships** or stays a training-only anti-stalemate device.
- **Stage 2 offline RL** — ML-Agents cannot train from an external dataset; the human-match
  Parquet corpus will need the `mlagents_envs` exit (§3.7) or a custom trainer.
- **ML-Agents resume behaviour:**
  - **Answered from the mlagents 1.2.0.dev0 source (2026-09-21):** self-play **Elo persists** across
    `--resume` (saved in `training_status.json`, restored as the starting Elo), but the **opponent
    snapshot pool does not** — `GhostTrainer.policy_snapshots` lives only in memory, so every resumed
    session rebuilds it from the current policy. With `save_steps: 50000` and `window: 10` it refills
    within the first ~40 minutes of a session. The launcher keeps its own permanent ONNX lineage in
    `training/pool/` + `agent_version` rows; re-seeding the ghost pool from it would need a trainer
    plugin (deferred).
  - **Answered from source:** Ctrl+C (and an env crash) reach `TrainerController`'s `finally:
    _save_models()` — a graceful stop always checkpoints. The launcher triggers it with a stop file
    (`rl.mlagents_entry`), because a detached supervisor has no console to send Ctrl+C to.
  - **Still to observe in the first real sessions:** TensorBoard curve continuity across resumes, and
    whether the **curriculum lesson** survives a resume (the curriculum is measured on *progress*, so
    even a reset lesson re-advances immediately from the restored step count).
- **Canary tolerances** (§9.7) — **first measurement (2026-09-21):** two canary runs of the same 8 fixed
  seeds on builds differing only by a refactor gave mean match length 88 s vs 100 s and a red/blue win
  split of 38/62 % vs 62/38 %. The sim's non-determinism (§2.2) is large at 8 matches, so the canary
  compares only aggregates (length, deaths, damage, zone flips) with a 35 % tolerance and ignores the win
  split. Tighten once more pairs of runs exist.

---

## 13. Implementation map and measurements (2026-09-21)

### 13.1 Where each decision lives

| Design | Implementation |
|---|---|
| §2.1 N processes, one match each | `training/rl/supervisor.py` → `mlagents-learn --num-envs N` over the headless build |
| §2.3 / §2.4 fixed-step clock, headless stripping | `RL/TrainingProfile.cs` (`Time.captureDeltaTime = 1/30`, not timeScale — the movement code caps a step at 1/30 s, so timeScale would change the game) |
| §3 agent per army, POCA groups, masks, heuristic | `RL/CommanderAgent.cs`, `RL/MatchRunner.cs` (one `SimpleMultiAgentGroup` per side, TeamId 0/1, manual Academy stepping) |
| §3.2 / §3.3 / §6 observation + action layout | `RL/CommanderObsLayout.cs` — the single definition; `Describe()` → obs_hash |
| §3.5 teacher / fixed opponent | `RL/ScriptedCommander.cs` = the Utility AI's fight judgement (`AI/UtilityScorer.cs`, extracted unchanged) + zone play the in-game AI lacks |
| §4 / §5 storage + logs | `RL/Telemetry/MatchLogger.cs` (NDJSON envelope), `TrajectoryWriter.cs`, `training/sql/*.sql`, `training/rl/ingest.py`, `training/db/docker-compose.yml` |
| §7 reward | `RL/CommanderRewardShaper.cs` (+ `Battle/BattleScore.cs`, shared with the tiebreak) |
| §7.5a tiebreak cascade | `Battle/BattleOutcome.cs` (`JudgeTimeExpired`, `BattleTiebreak`) |
| §8 map variety | `RL/ZoneRandomizer.cs`, `RL/MapAnalysis.cs`, `DeploymentZones.SidesSwapped`, `RL/LoadoutGenerator.cs` |
| §9 fingerprints, canary | `RL/Editor/RLFingerprintBuilder.cs`, `RL/Editor/RLBuild.cs`, `MatchRunner` canary mode, `launcher.canary_*` |
| §10 sessions, checkpoints, decisions | `training/rl/launcher.py` (decision table), `supervisor.py`, `procs.py`, `runs.py`; `/train` Claude Code skill in `docs/claude-train-skill.md` |

### 13.2 Measured while building it

- **Zone randomiser audit** — 200 layouts, 606 zones (1/3/5-zone counts 39/119/42), re-checked
  independently of the randomiser: **0** unreachable from either base, **0** overlaps, **0** within 70 m
  of a base, **0** outside the play area, radii 18.0–37.9 m, worst fairness 0.298 (limit 0.3), ~1.2
  attempts and ~6 ms per layout, no authored-layout fallbacks. One zone measured 69 % walkable on an
  81-point grid while passing the 25-sample test → coverage samples raised to 49.
- **Base anchors must be chosen, not assumed.** The painted deployment-zone centre, snapped to the NavMesh,
  lands on a small disconnected island (a castle wall top): from it *every* path was partial and the whole
  map read as unreachable. So is one of Red's 12 deployment hexes. `MapAnalysis` now anchors each base on
  the deployment hex that reaches the most probe hexes (482 of 488 walkable hexes reachable from both).
- **Headless throughput (scripted vs scripted):** one player ≈ 35× real time (8 canary matches, ~95 s
  each, in 20 s); 4 players recorded 60 matches in 49 s. Training speed will be lower (trainer inference +
  PPO updates share the 8 cores) — measure it in the first session.
- **Behaviour-cloning dataset:** 60 scripted matches → 828 `.demo` files, 147 MB, **44,224 experiences**,
  spec identical to the environment (loaded with mlagents' own `demo_to_buffer`).
  > **Correction (28.09):** the spec matched, the labels did not — each action belonged to the previous observation
  > (§3.5 note). Checking the spec was not enough; see `rl/demo_fix.py`.
- **End-to-end ML-Agents check** (`rl verify-env`, no training): behaviours `Commander?team=0/1`,
  observations `Armies 16×24`, `VectorSensor 239`, `Zones 8×20`, action branches `(4, 61, 4, 5)`.
  (28.09: `VectorSensor 300` after adding bush cover — see §3.3.)
- **First build** took 32 min (URP shader compile); later builds ~20 s from the shader cache. 1.7 GB.
- **Bugs found by the smoke tests, fixed:** `DemonstrationRecorder` [RequireComponent(Agent)] silently
  added a second, empty Agent when added before `CommanderAgent` (every demo was a 77-byte header, and the
  empty agent reported 0 observations); `Health.TakeDamage` ran a death twice when hit twice in one frame.
