# Training decisions

Changes to HOW the commander is trained — reward, curriculum, opponents, observations — with the evidence behind
each. Newest first. Per-run history (origin, sessions, evaluations, journal) is in `LINEAGE.md`; this file is for
decisions that apply to every run from a date on. Both are inside every backup zip.

## 2026-10-24 — Smaller textures + multiplayer client smoothing: new build, no duel (task AU)

- Sim-side code touched: `UnitController.MoveDeltaTime` private → internal (same expression; the multiplayer host
  sums it as its state clock) and `UnitGroundMotor.PlaceAt` keeps the replicated X/Z (client proxies only). Neither
  changes what a training match executes. Also: every .glb texture is now compressed and not readable (an import
  setting — not part of any hash; training players are headless).
- Build `c0094604…` → `059b9fc97e17-f8a4dc40fcd9-bd87728c` (rules and level unchanged), **728 MB instead of 1.74 GB**
  — each of the 8 parallel headless players loads less. **No new duel:** no code a training match runs changed.

## 2026-10-20 — Multiplayer playtest fixes: new build, no duel (task AU)

- Sim-side code touched: `UnitGroundMotor.PlaceAt` (new) and `UnitController.ApplyProxyPose` (now grounds through it,
  with NaN/∞ guards). Both run only on a networked CLIENT's replicated proxies; a training player never calls them.
  Everything else in this batch is view-only (minimap backdrop, tree instancer culling, rock culling, perf probe,
  SSAO settings, archer Mesh LODs) — the tree instancer and the probe were added to `ViewOnlyScripts`.
- Build `227ffb93…` → `c0094604d3a1-f8a4dc40fcd9-bd87728c`: rules unchanged; the level hash moved because the battle
  scene's direct dependencies (minimap and tree-instancer scripts, archer prefabs) changed — a map-side change, never a
  resume blocker. **No new duel:** code a training match never executes cannot change a scripted match.

## 2026-10-19 — Multiplayer seam batch R1: new sim_hash accepted with an unexplained duel shift (task AU)

- The multiplayer work (`.claude/Multiplayer/08-IMPLEMENTATION.md`) changed sim code once: stable unit ids instead of
  `GetInstanceID()` tie-breaks (same order), a seeded `SimRandom`, a `SimAuthority` switch, command-bus routing, snapshot
  and client-apply methods. Training builds contain no networking code (stripped and checked by `RLBuild`).
- Build `cf28de04` → `83af4ea3eee5-f8a4dc40fcd9-b4049a09` (rules and obs unchanged). The launcher will propose a new
  run `--initialize-from` the current one.
- Parity gate (`duel --red rush --blue bait`, 200 matches per run): old build 38.5% (400), the seam-batch build
  `cb3f0371` 38% (200), final build 46.4% (800). Tactics metrics agree within noise. The code between `cb3f0371` and the
  final build is an unsubscribed event plus landing-only fields; load and a dropped preloaded asset were ruled out.
- **Decision (user, 19.10):** accept the shift for now; the parity gate stays an open item (bisect if it matters later).
  Win rates of scripted duels are therefore NOT comparable across this boundary.
- Later the same evening: `BattleWinReason.Forfeit` appended (multiplayer only, never produced in training) → current
  build `227ffb9357f8-f8a4dc40fcd9-b4049a09`. No new duel: an unused enum value cannot change a scripted match.

## 2026-10-19 — Back to commander_026; artillery-only is not dominant (task AT)

- Re-analysis of evaluations 025 → 028: the decline is gradual and started at commander_027, where cloning 0.1 → 0.3 and
  beta 0.01 → 0.02 changed (with the battery). Training win rate vs scripted 49% → 40% across 027, 41% → 37% across 028;
  policy damage dealt ~2,800 → 2,200 per eval match, own deaths ~30 → 39. Those knobs act on every decision, not only
  the ~3 purchases per match, and pulled play toward the teacher while purchases stayed ~99% artillery.
- Balance test (new duel option `--red-buy artillery`): scripted Rush buying ARTILLERY ONLY vs Rush buying the balanced
  mix, 100 matches, random layouts — **55–45** (95% interval ~45–64%). Red bought 407 batteries and nothing else; blue
  bought 137 artillery / 64 cavalry / 53 infantry / 35 archers. Artillery-only is at most slightly stronger, so the
  policy's habit is learned rather than forced by balance.
- Reverted: beta 0.02 → 0.01; `singleBuyerPerSide` off (kept in code). Kept: 2-gun battery for 10 coins.
- commander_029 branched from commander_026 @ 56,585 (`--from-checkpoint`), cloning 0.1, 2 h — one change vs
  commander_026 (the battery), so its evaluation is readable.
- Result (2 h, step 145,297; 120 matches each): vs Rush 50%, vs Raider 54% (commander_026: 47% / 40%; commander_028:
  22% / 32%). The global knobs were the cause of the decline. Purchases remain ~97% artillery — the habit is untouched.

## 2026-10-18 — One buyer per side (task AS)

- Evidence: commander_027 (battery 10 coins / 2 guns, beta 0.02, cloning 0.3, 2 h) — vs Rush 45%, vs Raider 43% (flat), and
  still 98% artillery (1,128 of 1,150 training purchases; no infantry, no archers). Cause in the action design: every
  army had a purchase branch and any of them could buy each second, so saving up needed every army to pick "nothing"
  for ~50 s; each battery added another buyer.
- Change (user decision): only the side's lowest-id army may buy (`singleBuyerPerSide`, mask + guard); the scripted
  commander already bought this way, so the demonstrations match the policy's new action rules.
- New run commander_028 from commander_027, 2 h, cloning 0.3, beta 0.02.
- Result (2 h, step 176,147): vs Rush 22% (was 45%), vs Raider 32% (was 43%); purchases still ~100% artillery, now 2.9
  per eval match instead of 3.7 (only one army samples the buy). The rule works (0 non-buyer purchases) but did not
  change the preference. Not yet decided: keep it longer, or switch it off (`singleBuyerPerSide`).

## 2026-10-18 — Artillery battery (10 coins, 2 guns), entropy 0.02, cloning 0.3 (task AR)

Status: **commander_027 training** (from commander_026 @ 56,585; build `4484d066b736-70058bdaa4ff-b4049a09`).
- Evidence: commander_026 (after the fog-leak fix) 47% vs Rush, 40% vs Raider, still ~99% artillery purchases. Wallet
  reconstruction over 197 matches: it spends as soon as it can, never saving (median peak 17 coins, infantry costs 20),
  but also picks guns while cavalry / archers / infantry are affordable (66% / 28% / 10% of gun buys) — a learned
  preference plus no saving. Entropy ~0.3: other cards are barely explored.
- Changes (user decision): artillery card 5 → 10 coins and 1 → 2 guns (deploys as one battery; same army value per
  gun); `beta` 0.01 → 0.02 for all runs; this run clones the scripted demos at 0.3 (they save up and buy a mix).
- To judge: purchase mix and wallet peaks, and evaluations vs Rush / Raider.

## 2026-10-17 — Archers shoot from their reach; guns only shell spotted enemies (tasks AP, AQ)

Two simulation fixes, each a new run initialised from the last:
- **AP → commander_025** (from commander_024): archers were "in range" only when the attacked army's CENTRE was within
  0.7 × reach (front rank ~43 of 75 m against a column; AI-ordered blocks could stall and never fire). Now the nearest
  visible member within reach. Evaluations after 1 h / 3 h: vs Rush 42% / 52%, vs Raider 43% / 60% (commander_024:
  25% / 30%). Part of the jump is the fix itself (both sides' archers now fire), not learning.
- **AQ → commander_026** (from commander_025 @ 228,612): artillery reach 180 > sight 120 and its target pickers ignored
  fog, so guns shelled blocks nobody on their side could see. The policy reinforced with artillery only (720 of 721
  purchases in 120 evaluation matches) — suspected to exploit this. Build `4484d066b736-01ae438a50b2-230691c7`, demos
  re-recorded, cloning 0.1. To judge: does the win rate hold, and do purchases diversify?

## 2026-10-17 — Train on the archers battlefield; scripted commander fields archers (task AO)

Status: **implemented 17.10.** Build `0d124cffcca6-01ae438a50b2-230691c7` (level `[main] - battlefield (archers)`,
map id `main_battlefield_archers`). Observation/action shape and `obs_hash` unchanged → the new run initialises from
commander_023. The game itself changed since commander_023's build (tasks AK–AN: archers, typed armies, ×3 health,
cavalry −30 % speed, artillery range 180, formation march) — so this is a new run, and evaluations from here are not
comparable with earlier ones.

- **Level / roster:** `ArmyRoster_Archers` adds the archer card as the 4th card — exactly the `MaxCards` (4) the purchase
  branch already had, card indices 0–2 unchanged.
- **Scripted commander, engagement:** ranged armies judge the Utility verdict at max(55 m, reach) (archers 75 m), since
  their attack order shoots from 0.7 × reach.
- **Scripted commander, purchases (`scriptedBalancedPurchases`, hashed, on):** save up for the card whose type the side
  fields the fewest armies of. Evidence: 12-match duel (bait vs rush) on the archers level with the old rule —
  reinforcements 186/186 artillery (5 coins = the only card ever affordable), so the scripted side never bought archers.
  Same duel with the new rule: 37 artillery, 17 cavalry, 16 infantry, 8 archers; bait 6–6 (was 5–7); 0 draws/clock-outs;
  archers in the opening army in 10/12 matches.
- **Demos** re-recorded on the build (the scripted teacher now demonstrates archer purchases); cloning 0.1, as in
  commander_023.
- **Revert:** `levelScene` back to `[main] - battlefield`, `scriptedBalancedPurchases` off.

## 2026-10-14 — PROPOSAL: race-urgency potential, opening matches, a Raider opponent (phased, one run)

Status: **implemented 14.10, all switches OFF; phases not started.** Build `5a494ecbd649-2f5639a054e9-bea0c283` (code
fingerprint changed; rules and observation fingerprints unchanged, so the cloning demos still apply). Reward suite 22/22
(6 new `Race_*` tests). Raider validated by duel on random layouts, 100 matches each: **57% vs Rush, 41% vs
BaitAndFlank**; it contests enemy-held zones a little more than Rush (11.5% vs 9.4% of snapshots; 0.78 vs 0.63 retakes
per match). Unseen-opponent baseline: **commander_022 vs Raider 26/60 (43%, 95% interval 32–56%)**, against 29/60 vs
Rush. The three switches are turned on one phase at a time, so each change can be judged on its own.

**Phase A started 14.10** as **commander_023** (initialised from commander_022 @ 157,335; cloning 0.1; wRace 0.22,
wPoints 0, opening 0, Raider weight 0 — read back from match_start). Session 1 started without cloning (a new run from a
fingerprint change needs an explicit `--bc`) and was stopped at step 0; training runs from session 2.
Interim at 2.2 h (step 94,044): **vs Rush 30/60 (50%)**, **vs Raider 29/60 (48%)** — against 29/60 and 26/60 for
commander_022, so within the noise. Middle zone taken in 34/60 at 96 s (was 32/60 at 100 s); policy first to it in
19/60 (was 16). Not judged yet: the plan is 3–4 h.

- **Evidence: the plateau is the opening race for the middle zone, not fighting.**
  - Evaluations since 11.10 (commander_020 / 022): 26, 32, 24, 24, 29/60, 22/51, 29/60. Flat at ~45% for ~20 h of
    training while self-play Elo rose 3124 → 3693. Earlier plateau fixes did not move it: reward weights
    (commander_017), 50% scripted opponents (017), 512 network (018), more hours (020/022).
  - How the latest evaluation (commander_022, 29/60) was decided: by army destroyed the policy went 8–2. By points it
    went 21–29, and its losses were lopsided: it had ~100 points (median) when the scripted side reached 200.
  - Zone timeline (snapshots every 5 s, `training/analysis/zone_race*.py`): the policy took its near zone at 36 s (scripted
    33 s) but the middle zone in only 32/60 matches at 100 s on average (scripted 43/60 at 55 s). The side that took the
    middle first decided the match: policy first → 14 of 16 won; scripted first → 29 of 41 lost. Between 40 and 90 s
    of a lost match only 4% of the policy's units stood on the middle zone (23% in wins). It rarely lost a zone it
    held (0.17 per match). Neither side ever scored from the far zone.
  - The cloning ablation (13.10, below) fits: without cloning the policy took even its near zone late (58 s) and the
    middle in 19/60 matches.
- **Why the current reward does not carry this.** Φ already contains the enemy's paying zones (Z), capture progress
  (κ) and the points lead (P), but as separate linear terms. When the scripted side takes the middle, Φ drops once by
  ~0.15 and then P drifts down by only ~0.001 per second, so there is almost no continuing "the race is slipping"
  signal. Being 50 points behind costs the same whether the enemy scores 1 or 3 points per second.
- **Change A: projected-race potential (`wRace`, shaping only).** Φ_race = wRace · tanh((T_enemy − T_mine) / τ),
  where T_side is the time that side needs to reach the target at its current paying rate, capped at the time left
  on the clock (if the clock ends first, the projected points at the clock are compared instead). It combines "how much
  they have" and "how fast they are scoring" into one urgency measure, on any layout (no home or middle zone is hard-
  coded). It is a state function, so it keeps every guarantee of §7.3: antisymmetric (zero-sum), bounded, path-
  independent over a match (cannot be farmed), optimal policy unchanged. It replaces the P term rather than adding to it
  (wPoints → 0 when wRace is on) to keep Σ|w| < 1 and avoid double counting. Expected effect: faster learning only, by
  giving the critic a better first guess of who is winning; whether it breaks the plateau must be measured.
- **Change B: opening matches (`openingMatchFraction`, `openingMatchSeconds`).** In self-play, a share of matches (30%)
  is cut to 90 s; the clock then decides on points (±1, the existing rule). The result of such a match is almost
  entirely the opening, so its learning signal about the decisive phase is much less noisy than a full match's. Not
  "more openings per hour" (only ~+15%). The observation already shows time remaining (fraction and seconds), so the
  policy knows the match is short. Risk: it may learn short matches as a separate game; the full-game evaluation is
  the check. Eval, record and duel keep the full game.
- **Change C: Raider scripted style.** Rush logic for the main force; one fast army (cavalry if it has one) goes to
  the enemy's nearest held zone, stands in it so it stops paying and captures it if unopposed, retreats from a clearly
  stronger enemy and raids again. Teaches what no current opponent shows: defending your own zones, raiding as an
  option, and punishing a split opponent in the middle. Training opponent only: cloning stays on the Rush/BaitAndFlank
  demos. Must be validated with `duel` against Rush and BaitAndFlank before it trains the policy (target 35–60%).
  `evaluate --style raider` measures the policy against it; the first such evaluation (before training on it) is the
  "unseen opponent" baseline for the thesis.
- **Rejected: punishments outside Φ** (penalties for losing zones, for attacks, per second without the middle). They
  change the optimal policy, invite side effects (never take a risky zone, never fight), break zero-sum unless written
  as mine − theirs, can drown the ±1 result, and would hard-code a diagnosis that only holds on the authored map:
  training uses random layouts with 1/3/5 zones, where there is often no "middle".
- **Plan (one new run, initialised from commander_022, cloning 0.1):**
  1. Build with all three switches off; validate the Raider with duels; baseline `evaluate --style raider` of commander_022.
  2. Phase A: wRace on (wPoints 0), 3–4 h; evaluate vs Rush and vs Raider.
  3. Phase B: + opening matches 30% / 90 s, 3–4 h; evaluate both.
  4. Phase C: + Raider in the style mix (Rush 1 : BaitAndFlank 1 : Raider 1), 3–4 h; evaluate both.
  The switches are training settings, outside the game fingerprint, so a phase change is a forced rebuild of the same
  build folder and a resume of the same run (as on 08.10 and 12.10).
- **Judge it by:** the full-game evaluation vs Rush clearly above 48% (60 matches: about +10 points to be outside the
  noise), the middle zone taken earlier than 100 s and in more than 32/60 matches (rerun the zone analysis), and the
  Raider evaluation before vs after phase C.

## 2026-10-13 — Ablation: cloning off → the policy drifts at once; cloning restored from the last cloned checkpoint

- **Test:** commander_020 resumed with `--no-bc` (sessions 10–11, 2.5 h, ~130k steps), nothing else changed.
- **Result:** evaluation 9/60 (15%, 95% interval 8–26%) against 22/51 and 29/60 just before; self-play Elo still rose
  (3596 → 3660). More attack orders (67 per match, from 50), fewer armies on zones, middle zone taken in 19/60 matches.
- **Reading:** self-play alone optimises against the policy's own recent snapshots and forgets play that works against
  other opponents. Cloning is an anchor, not the cap. The "cloning caps the policy at the teacher" idea is rejected.
- **Restored:** commander_022 = commander_020 @ 939,388 (the last cloned checkpoint), `--bc --bc-strength 0.1`; after
  ~3 h it evaluated 29/60 (48%), back at the plateau. commander_021 is an abandoned branch (20k steps at the default
  cloning strength 0.5, stopped by hand; a branch with `--bc` takes 0.5 unless `--bc-strength` is passed).

## 2026-10-12 — Plateau ~44% vs scripted: cloning 0.5 → 0.1, then scripted opponents 50% → 25%

- **Evidence:** commander_020 evaluations on the new rules 26, 32, 24, 24 of 60 = 106/240 (44%); training win rate vs
  scripted 44, 60, 52, 43% by session. Self-play Elo kept rising (3124 → 3444), 0 self-play draws.
- **Cloning 0.5 → 0.1 (session 5, `--bc-strength 0.1`, kept on resume):** no effect — eval 24/60 again. The cloning
  loss stayed ~0.010: the policy plays like the teacher by itself, it is not being held there.
- **Scripted opponents 50% → 25% (`RLTrainingSettings.scriptedOpponentFraction`, from session 6):** the teacher has
  taught what it can; more self-play to find play the teacher does not show. Not 0: pure self-play collapsed under
  fog on 27.09. Watch self-play draws and clock-outs as the collapse signal. Not fingerprinted → same run, forced
  rebuild. Verified: scripted share of policy matches 35% (session 5) → 13% (session 6, 48 matches).
- **Revert:** `training/revert/20261012-scripted-fraction/` (asset copy + README).

## 2026-10-11 — Contested flags pay nobody, race to 200, reward counts paying zones, scripted garrisons

- **Evidence:** commander_018 (512) plateaued: evaluations 22/60 and 23/60 (37–38%), level with the 256 network.
  Breakdown of the 37 losses of the 23/60 evaluation: all on points (enemy 100, policy 44); 19 "kept the 1 zone it
  took, enemy held 2", 9 never captured, 9 lost zones it had taken. In losses it captured 0.95 zones vs the enemy's
  2.05, took its first zone at 43 s vs 32 s, stalled at ~50% on captures it never finished (only 5–7% of its capture
  time contested), lost 5.5 armies vs 1.9 in wins, and retook 0.14 enemy zones per loss. Two zones finished the race
  in 50 s, so a side that fell behind rarely had time to cross, contest and retake.
- **Rule:** a held zone pays only while no enemy unit is inside (one unit is enough — holding a flag means
  garrisoning it; user decision, no strength threshold). Target 100 → 200. Training clock 300 → 600 s
  (curriculum 120/200/300 → 240/400/600).
- **Reward:** Z(s) counts the zones PAYING each side, so contesting an enemy flag raises Φ at once and a retake is worth
  twice a neutral capture — as a state, never an event bonus (RL-DESIGN §7.3/§7.6). κ 0.15 → 0.4 (finish captures),
  wArmy 0.15 → 0.10 (fight for flags, not trades), wPoints 0.30 → 0.22; Σ|w| with κ = 0.98.
- **Observation:** zone slot 12 = "paying" (public on the HUD; shape unchanged).
- **Scripted commander:** garrisons every held flag with its smallest army inside; the eval opponent changed with it.
- **Consequence:** a new run (initialised from commander_018 @ 417,843). Win rates are NOT comparable with earlier
  evaluations — different rules and a different scripted opponent.
- **Revert:** switches `BattleOutcome.contestedZonesScore`, `RLTrainingSettings.zoneTermCountsPayingZones` /
  `scriptedGarrisonHeldZones`; file copies and README in `training/revert/20261011-contested-points-race/`.
- **First results (commander_020):** training win rate vs scripted 37% → 44% → 60% over 5.5 h; evaluations 26/60 (43%)
  and 32/60 (53%) — the first evaluation above 50% against the scripted commander since the points race (06.10).

## 2026-10-09 — Network widened 256 → 512 hidden units (commander_018), function-preserving

- **Evidence:** the win rate vs the scripted commander inside training stayed ~40% under two reward settings —
  commander_016 (12 h: 40, 44, 37, 38, 40, 43%) and commander_017 (5.6 h, zone-heavier reward, 50% scripted games,
  cloning 0.2: 39, 43, 39, 36% = 171/446). The reward was not the limit; capacity is the next suspect.
- **How:** `rl/widen.py` (Net2WiderNet): each hidden unit copied ×2 (interleaved), readers split their weights over
  the copies with a small zero-sum random asymmetry (so the copies can diverge), attention query × 1/√2 (ML-Agents
  scales q·k by √embedding_size). Adam state dropped (fresh optimizer). Verified by strict loading into the real
  ML-Agents actor and POCA critic on 120 recorded states: max |Δ action probability| 6.0e-7, |Δ value| 1.8e-7;
  a deliberately broken widening (no query scaling) shows 6e-3, so the check can fail. Smoke session: ML-Agents
  loaded the policy and critic with no warning (only "Optimizer:adam … Initializing", intended); Elo 3001 → 2998.
- **Run:** commander_018 = commander_017 @ 444,059 widened; trains at 512 (recorded in run.json `network`; every
  session config and every evaluation now takes the run's width — a wrong width would NOT fail in ML-Agents, it
  silently reinitialises the network).
- **Undo (back to 256 from the same point):** `train --hours N --from-checkpoint commander_017@444059 --bc`. The
  256 checkpoint is kept in results/commander_017, in `training/checkpoints_keep/commander_017-444059-h256/`
  (with SHA256SUMS, ONNX, trainer config) and in backup `rl-backup-20261009-113214-…-step444059.zip`.
- **Judge it by** the training-time win rate vs scripted over the next sessions (≈150 games per 2 h).

## 2026-10-08 — Plateau at ~40% vs scripted: zone-heavier reward, more scripted games, lighter cloning

- **Evidence:** commander_016's win rate against the scripted commander INSIDE training stayed flat for 12 h
  (sessions 1–6: 40, 44, 37, 38, 40, 43%); its 60-match evaluations swung 30 → 38 → 32 → 45 → 18% (98/300 = 33%
  overall). The apparent rise was evaluation noise. It kept fewer armies on held zones than the scripted commander.
- **Reward:** wZones 0.4 → 0.45, wPoints 0.2 → 0.3, wArmy 0.25 → 0.15 (wEconomy 0.03, κ 0.15). Σ|w| with κ = 0.9975
  < 1; zones still > army. Potential-based, so the optimal policy is unchanged; only the learning signal moves.
- **Opponents:** `scriptedOpponentFraction` 0.35 → 0.5 (half of self-play matches have one scripted side).
- **Cloning:** strength 0.5 → 0.2 (`--bc-strength 0.2`), so imitation no longer caps the policy at the teacher's style.
- Reward weights and the opponent mix are not in the fingerprint (retunable mid-run), so the existing build folder was
  force-rebuilt. New run **commander_017**, branched from commander_016 @ 668,586 (the 45% evaluation checkpoint).
- **Judge it by** the training-time win rate vs scripted (≈80+ games per session, far less noisy than a 60-match
  evaluation) as well as evaluations. Watch fighting: flanks, attacks from cover, losses by army destroyed — if they
  fall sharply, raise wArmy back toward 0.2.

## 2026-10-07 — Evaluate on 60 matches; artillery rebalance

- **`evaluate` defaults to 60 matches** (was 20). Evidence: the same checkpoint (commander_016 @ 239,758) went 3/20
  (15%) and then 18/60 (30%); a 20-match rate swings by roughly ±20 points, larger than the progress between sessions.
- **Artillery** (rules change → new run commander_016 from commander_015): attack 12 → 24, blast radius 7 → 14 m, card
  cost 10 → 5. RL openings read the card cost, so random loadouts buy guns at 5. Demos re-recorded on that build.
  Side effect: the king's army value (5 × the dearest carded unit) falls 50 → 25.

## 2026-10-06 — Win by victory points; income ×4

- **Win rule:** holding every zone no longer ends the battle. Each held zone pays 1 point per second; first to 100
  wins (`PointsReached`); the clock's first rung is points. Losing all flags is now recoverable, so the policy can
  learn to recapture.
- **Observation:** own/enemy points ÷ 100 in reserved vector slots 2–3 (shape unchanged; new obs_hash).
- **Reward:** Φ += 0.2 · (points lead / 100). To keep Σ|w| (with κ) < 1: wZones 0.5 → 0.4, wArmy 0.3 → 0.25,
  wEconomy 0.05 → 0.03, wPoints 0.2 (Σ 0.94). PointsReached pays ±1.
- **Income:** base 0.05 → 0.2/s; each held zone adds base / zoneCount (all zones = double).
- Result so far: vs scripted 0/29 (training matches, session 1) → 2/20 → 4/20 (commander_015); after the artillery
  change 5/20, 18/60 (commander_016).

## 2026-10-04 — New 1000 m battlefield: offsets ÷ 32 (obs v2), sight ×2, close-range sight through ranks

- **Level:** training now loads `[main] - battlefield` (1000 m, lake with a bridge and two fords, woods as cover; task Z).
  Needs a new build (levelScene is hashed). Map changes never block a resume.
- **Offsets ÷ 32 (was ÷ 16), `CommanderObsLayout.Version` 2.** Trainer runs with `normalize: false`, so the scale of the
  relative hex offsets (armies, zones, bases, order targets: dq, dr, dist) is what the network sees. ÷ 16 was set for
  the 500 m map (widest offset ≈ 2.6); on the new map (~70 hexes corner to corner) it would reach ≈ 4.5 — outside
  everything the policy has seen and large enough to dominate the 0..1 features beside it. ÷ 32 puts the widest offset
  back near 2.2. `offsets/32` is now part of the layout text, so obs_hash changes. Input SHAPE unchanged → the next run
  can `--initialize-from` commander_012; the offset weights see halved inputs and re-adapt.
- **Sight ×2** (UnitType assets: infantry 110, archer/artillery/ruler 120, cavalry 140; default 120). Measured (editor,
  ~75 units, scripted watch): fog tick 1.57 → 2.71 ms per team (march 1.09 → 2.31), enemy units spotted per tick
  9.1 → 13.5. Headless that is roughly +1 ms per team per decision.
- **Ranks screen only at long range** (`VisibilitySystem.unitCoverRangeFraction` 0.5): within half the eye's sight range
  other units' bodies no longer block sight lines; terrain and concealment still do. Staggered 5×3 block vs a 5-man
  line: back ranks hidden from 54 m out (mid rank at 56 m > 55), all 15 seen at 30–45 m (old rule: 5/1/0 at every range).
- **Unit speeds** (infantry 14, archer 10, ruler 20 = ×2; cavalry 19.5 = ×1.5; artillery 15 = ×1.5 — user revision) for the doubled map. The `move_speed` capability is now ÷ 20 (was ÷ 10) so the input stays in the trained band; same layout v2 (not built yet). Matches play faster in game time; MoveDeltaTime still caps a step at 1/30 s and steps are clamped to the goal, so arrival is unchanged.
- **Expect:** a stage-1 eval of the old policy on the new map is a NEW baseline, not comparable to earlier ones.

## 2026-10-02 (later) — Second teacher: BaitAndFlank, validated against the rush before it is cloned

- **What:** the scripted commander has STYLES (`ScriptedStyle`, append-only): `Rush` (the original) and `BaitAndFlank`
  (`RL/BaitAndFlankTeacher.cs`). Per side per tick: the side works ONE zone (the not-securely-held one nearest its
  centre); the army nearest it is the BAIT and plays the rush logic; every other army goes to a STAGING hex beside
  the zone — off the enemy's approach line (enemy base → zone), slightly on its own side, preferring bush cover —
  split over both sides of the line so the strike comes from two directions; all flankers attack the first known
  enemy in/next to the zone or the one fighting the bait; after 30 s waiting with the zone still not ours they walk
  in (no demonstrated passivity). Same information as the policy (fog, own orders, public base positions).
- **Validation gate (new `rl duel`, scripted vs scripted, no trainer):** BaitAndFlank vs Rush at stage 1, 100 games,
  random layouts: **58W 42L** (bait wins 30 all-zones / 24 army destroyed / 4 time; rush 20 / 11 / 11). Bait's
  tactics vs rush: hidden 6.8% vs 2.8%, attacks from cover 5.4% vs 3.7%, surrounds 0.21 vs 0.07 per match, flanks
  3.6 vs 3.28, armies per occupied zone 1.74 vs 1.29. A pass (±10%), not a landslide — the manoeuvre does pay in
  these rules.
- **How it enters training (`RLTrainingSettings.scriptedStyleWeights` = {1, 1}, not hashed):** each scripted side
  rolls its style per match — the scripted OPPONENT (35% of self-play games) is half rush / half bait, and the
  demonstrations are recorded the same way (40 games: 8 rush-rush, 21 mixed, 11 bait-bait; label check 100% MOVE).
  Eval and canary stay Rush (the fixed opponent and the drift check must not move) unless a style is forced with
  `--rl-red-style/--rl-blue-style`. Logs: `controllers.red/blue` = "scripted" (rush) or "scripted:bait".
- **Run:** commander_012 initialised from commander_011 (step 279,141, global 3.19M), BC 0.1 constant on the mixed
  demos, stage 1. Judge on: stage-1 eval vs 50% (rush opponent), the tactics columns vs the 02.10 baseline, and
  `rl duel`-style games of the policy vs the bait teacher once there is an eval for it.
- **Still open:** fading cloning out; zone placement biased toward bushes; an ambusher/holder teacher (hidden zone
  block — still ~0 s/match for every style).

## 2026-10-02 — Measure tactics, not only wins; baseline before any specialist teacher

- **Decision:** every match logs per-side tactics (`RL/Telemetry/TacticsTracker`, in `match_end.tactics` →
  `match_outcome.final_state`), and `rl evaluate` prints policy vs scripted and stores the summary with the
  evaluation (LINEAGE "tactics" column). Measurement only — never in the observation or the reward. Specialist
  teachers are judged by these numbers, and each teacher must first BEAT the current scripted commander in
  scripted-vs-scripted games before its demos are used (a teacher that loses teaches losing; an ambusher that
  cannot beat the rush also means the rules do not reward ambushing).
- **Baseline — commander_011 at step 279,141 (global 3.19M), stage 1, 100 games, random layouts: 50W 50L (50%).**

  | per match unless % | policy | scripted |
  |---|---|---|
  | army time hidden in bushes | 3.1% | 2.5% |
  | zone blocked unseen (s) | 0.2 | 0.1 |
  | attacks launched from cover (≥50% concealed) | 2.0% | 1.4% |
  | attack orders | 26.9 | 15.8 |
  | FLANKED inflicted | 2.69 | 2.70 |
  | SURROUNDED inflicted | 0.04 | 0.03 |
  | … of the shocks, by 2+ attacking armies | 2.56 | 2.65 |
  | own armies per occupied zone | 1.43 | 1.37 |

- **Reading:** concealment, hidden zone blocks and attacks from cover are at the teacher's (incidental) level —
  nobody uses bushes. Flanks are frequent and EQUAL on both sides, and ~95% involve 2+ attackers: they come from
  several armies piling into the same melee, not from deliberate manoeuvre — so "2+ attackers" does NOT isolate
  bait-and-flank. A sharper measure for the teachers' run: a flank whose second attacker joined the fight several
  seconds after the first (the bait held, the flanker arrived), or arrived from cover. The policy re-targets attacks
  ~70% more often than the teacher.

## 2026-10-01 — Armies see their teammates' orders (coordination channel); no central commander, no sequential decisions

- **Problem:** the policy is ONE network evaluated once per army, all armies deciding simultaneously and
  independently (RL-DESIGN §3.1). Team sight is shared (`EnemyKnown`) and friendly position / size / health /
  in-combat / moving were observed, but NOT what a teammate was ordered to do. "One army baits the zone, the others
  wait in the bush and flank" needs exactly that: without it every army reads the same situation and picks the same
  thing (all rush).
- **Decision:** each FRIENDLY entry of the "Armies" buffer carries that teammate's order in force — move / attack /
  retreat one-hot (all zero = no order yet; HOLD keeps the previous order) and its target as dq, dr, dist from the
  OBSERVER (an attack points at the target army's currently known position). Enemy entries stay zero (nobody sees the
  enemy's orders). `CommanderAgent.PublishOrder` → `RLTickContext.ArmySnap.HasOrder/Order/OrderTarget`, published by
  `MatchRunner.DecisionTick` after `Build` and before any decision, so all armies see the orders as they stood at the
  end of the previous tick. Reserved army-entity slots 17–22 (`CommanderObsLayout.ArmyOrderSlot`); 1 reserved slot
  left. Input SHAPE unchanged (`vec300|armies16x24|zones8x20`), new `obs_hash` `afa157f61815` → new run
  **commander_011 initialised from commander_010** (step 2,482,630, global ~2.92M); demos re-recorded (470 files,
  label check 100% MOVE at match start). Measured in the recorded trajectories: 97.8% of friendly entries carry an
  order (move 57k / attack 15k / retreat 2.6k), 0 non-zero order slots on 36k enemy entries. No multiplayer cost:
  a side's own orders already exist on its client.
- **Rejected:** (1) a CENTRAL commander (one agent per side, per-slot action heads) inside ML-Agents — the attention
  encoder pools all entities into one vector before the heads, so a slot head cannot tell which army it commands;
  one sample per side per second instead of 3–5; fixed army cap; new run from scratch (~20 h to recover). The proper
  version (custom PyTorch trainer, per-entity pointer heads) is ~2–3 weeks and belongs with the Stage-2 move off
  mlagents-learn. (2) SEQUENTIAL decisions within a tick (army k sees armies 1..k−1's fresh choices) — user's call:
  not now.
- **Reserved slots are not a hard limit:** when padding runs out, the plan is model surgery (widen the first layer
  with zero-initialised columns for new inputs — the network behaves identically and learns to use them), not a
  restart.
- **Context — where training stood (commander_010, BC 0.1 since 29.09):** stage 0 (120 s, one zone) plateaued at the
  teacher's level (eval 50% / 100 games; training games vs scripted ~44%); after the curriculum moved to stage 1
  (200 s, three zones, budget 50) at global 2.0M, eval 50% / 100 games at 2.49M, training games vs scripted 35 → 38 →
  41% over sessions 6, 9, 10. Self-play Elo 1427 → 2338 (relative only).
- **Context — bushes are not used (measured 01.10 on ~430k policy decisions):** armies partly concealed 3–4% of the
  time and move orders onto bush hexes 6–7% (random-target baseline 5.4%) — identical to the scripted teacher, which
  never seeks bushes. Not for lack of opportunity: 39% of randomly placed zones have bush cover within ~24 m of the
  centre. What concealment does in the rules (code read 01.10): it only blocks SPOTTING (contact or the same bush
  reveals); hidden units DO count in a capture zone (both sides inside → the bar freezes, so a hidden army blocks a
  capture unseen); a charge gets 1.6/1.3/1.1× on its first blows with a 25 m run-up, only 40% of that vs a braced
  defender facing it; FLANKED = 1.25× damage taken / 0.9× dealt for 6 s, SURROUNDED = 1.5× / 0.8× for 8 s. So an
  ambush roughly doubles the opening blows, and a hidden zone block costs the enemy the zone.
- **Not decided yet (proposals, 01.10):** bush/flank metrics in `evaluate`; zone placement biased toward bush cover;
  cloning faded out over ~1.5M steps instead of constant; several scripted teachers (holder, ambusher/flanker,
  bait-and-flank) used in the early curriculum stages only.

## 2026-09-28 (evening) — Don't drop behaviour cloning yet: branch from the best checkpoint with a weaker pull (0.2)

- **Evidence (commander_009):** with aligned labels and constant BC 0.5 the stage-0 eval went 42% (135k steps) → 52%
  (433k), level with the teacher (~50% vs itself), while training games vs scripted stayed flat at ~40% — the pull
  held it at the teacher's level. One session WITHOUT cloning (433k → 659k, `--no-bc`) fell to **15%** (6W 34L): first
  order MOVE 100 → 83%, HOLD 21 → 28%, retreat 2 → 6%, the scripted side took the zone in 31/40; training games vs
  scripted fell 43 → 38 → 33% across that session. About 65% of training games are against its own snapshots, and
  under fog nothing but the teacher anchors it to what beats the zone rush.
- **Decision:** new run **commander_010** initialised from commander_009 **at step 432,922** (the 52% point; its full
  training state survived only in the backup zip `rl-backup-20260928-182349-…-step432922.zip`), with constant BC at
  **0.2** instead of 0.5 — still anchored, more room to surpass the teacher. The worse session is discarded rather
  than trained out of.
- **Tooling added for it:** `train --from-checkpoint RUN@STEP` (finds the `.pt` in `results/` or the backups, copies
  it into the new run's folder, loads it via the behaviour's `init_path` — mlagents' `--initialize-from` can only take
  a run's latest checkpoint — and records parent step / Elo in the lineage), and `train --bc-strength X` (a resumed
  run keeps its last cloning strength).
- **Next judgement:** stage-0 eval vs 52%. If it rises, lower the pull further in later sessions (e.g. 0.1) before
  removing it; if it falls, 0.2 is too weak for now.

## 2026-09-28 (later) — ROOT CAUSE: demo labels were one step late; behaviour cloning taught "repeat your last order"

- **Bug:** ML-Agents' `Agent.SendInfoToBrain` (com.unity.ml-agents `Runtime/Agent.cs`, lines ~1111/1145) writes the
  agent's `StoredActions` into the recorded AgentInfo BEFORE `DecideAction` (~1405) runs, and mlagents'
  `demo_loader.make_demo_buffer` keeps the pair. Every demo step was (observation at t, action decided at t−1).
- **Evidence (22,869 scripted demo steps, commander_008 checkpoint 143,694):** at match start (army standing, <2% of
  the clock) the recorded label was HOLD 100%; the match logs show the teacher MOVEd there 144/145 times; the same
  labels shifted one step read MOVE 100%. The overall mix barely changes under the shift (hold 19 / move 61 / attack
  16→15 / retreat 4), so the imitation loss looked healthy (0.35). The model had learned the recorded labels
  faithfully (P(HOLD) 0.96 at match start) — and since a fresh army's "last order" is HOLD, "standing → HOLD, moving →
  MOVE" means it never starts walking. HOLD rose AS the imitation loss fell (commander_007, 008), in every cloning run
  since commander_004.
- **Fix:** `training/rl/demo_fix.py`, installed by `rl.mlagents_entry` before mlagents-learn: each step is re-paired with
  the NEXT record's stored action (= the action decided at that step), per .demo file, never across an episode end;
  a non-terminal last record of a file is dropped. The .demo files on disk and the Unity side are unchanged, so the
  current demos and build stay valid. Regression check: `record-demos` and `doctor` require ≥ 80% MOVE on match-start
  demo steps (now 100% on 339; the bug reads 0%).
- **What this corrects:** the entry below diagnosed "BC annealing + entropy collapse". Wrong: the imitation target
  itself was wrong, and a constant pull toward it made it worse. Its changes stay for now because they are harmless
  with correct labels — constant BC 0.5, beta 0.01, bush-cover observations — to be re-judged after the next run. The
  0.2 time-limit tiebreak (two entries below) also treated a symptom of this bug; it stays (the passivity argument for
  it still holds) but was not the cause of commander_006's collapse. Earlier readings of the HOLD collapse as a
  reward/optimisation problem (commander_004–008 journals) are superseded by this entry.
- **First run affected:** the next session of any run that clones (no rebuild or re-recording needed).

## 2026-09-28 — Constant behaviour cloning, higher entropy bonus, and the commander can see bushes

> **Superseded diagnosis** — see the ROOT CAUSE entry above. The observation change (bush cover) stands on its own
> merits; constant BC and beta 0.01 are kept provisionally.

- **Settings:**
  1. Behaviour cloning at a CONSTANT strength 0.5 (`rl/supervisor.py` `BC_STRENGTH`, `BC_ANNEAL_STEPS = 0` =
     mlagents' constant schedule), no longer annealed linearly to 0 over 150k steps. A run whose first session cloned
     keeps cloning on every resume; `train --no-bc` ends it (e.g. once the policy beats the scripted teacher).
  2. Entropy bonus `beta` 0.005 → 0.01 (`config/commander.yaml`).
  3. Observations (new `obs_hash`, shape `vec300`, needs a fresh run + re-recorded demos): a 4th terrain feature per
     disc hex, **bush_cover** (0..1, share of the hex under a bush, precomputed once by `MapAnalysis`), and the first
     reserved vector slot = **self_concealed_frac** (share of the army's own units hidden in a bush now). RL-DESIGN
     §3.3 had planned `cover` in the terrain window; it had never been implemented.
- **Evidence (commander_007, stage-0 eval 1W 39L):** not a reward bug (the reward sign is right on both sides,
  swapped or not) and not a failure to imitate (BC loss 1.34 → 0.37; when the policy moves, 87% of moves point at
  the zone vs 98% for the scripted commander). It stops moving: on its first order of a match it HOLDs 135/142 times
  (scripted MOVEs 144/145), and HOLD grew 33% → 82–86% across the session as the BC pull faded and entropy collapsed
  5.6 → 1.0 within ~80k steps. A move order reaches at most 4 hexes and HOLD only continues it, so a holding army
  stops short. In self-play games moving early won 47% vs 37% — the drift is optimisation, not incentive; the 0.2
  tiebreak (entry below) did not stop it (commander_006 94% HOLD, commander_007 86%).
- **Rejected: masking HOLD for an idle army.** It would remove the ambiguity, but "stand still on purpose" is a real
  decision — holding a zone (what the scripted teacher does inside the circle), waiting in a bush for an ambush or a
  flank. MOVE to the own hex is not a substitute: it re-forms the army and can walk units out of a bush edge. Per
  RL-DESIGN §7.5c passivity is priced by the reward and the win conditions, not by removing actions.
- **Deferred, to test on its own:** a slower decision tick (1 s → 2–3 s). Better credit per order and half the orders
  to replicate in multiplayer, but a separate variable — change one thing at a time.
- **Expectation:** on stage 0 (120 s, one zone, small armies) ambushes are unlikely; the goal there is that the policy
  reliably walks to the zone. Bush inputs make ambush *learnable* later; the scripted teacher never uses bushes, so
  that behaviour can only come from RL, not from cloning.
- **First run affected:** the next fresh run (build `e7c282804dbe-eb60d092b3b0-64137865`).

## 2026-09-28 — Time-limit tiebreak on army value / damage pays 0.2, not ±1

- **Setting:** `RLTrainingSettings.timeoutTiebreakReward = 0.2` (`Assets/Data/RL/RLTrainingSettings.asset`), applied in
  `CommanderRewardShaper.Terminal`. Logged in every match's `match_start.reward.timeout_tiebreak`.
- **Scope:** only matches the clock ended AND the tiebreak decided on **army value** or **damage dealt**. Holding more
  zones or more capture progress at the clock, all zones held, and army destroyed still pay ±1. The in-game rule for
  players is unchanged. Still zero-sum; the potential-based shaping still telescopes. Tests:
  `RewardShapingTests.OutlastingTheClockOnArmyValue_PaysOnlyAFraction`, `TerritoryAndRealWins_StillPayInFull`.
- **Why:** paying a full win for out-lasting the clock with the bigger army rewarded passivity. commander_006
  (fresh, stage-matched behaviour cloning) started close to the demos (46% move) and drifted to 94% HOLD within 30
  min; most of its self-play games ran to the 120 s limit and were decided by the tiebreak. Under fog, not moving
  is the safest way to keep army value. It lost 0/40 on stage 0 to a scripted commander that simply walks onto the
  zone (scripted Red wins 50% there).
- **First run affected:** the next run started after 28.09 (needs a new training build — the code changed).
- **Outcome (commander_007):** necessary but not sufficient — HOLD still rose to 86%; see the entry above.

## 2026-09-28 — Follow RL-DESIGN §3.5 strictly: teacher demos per curriculum stage, judge runs per stage

- `record-demos` deals its players round-robin to the curriculum stages (half short one-zone games); earlier
  full-game-only demos are archived under `logs/demos/_archive/`.
- Original curriculum pacing kept (~2M steps in the short/small/one-zone stage). A 10× faster curriculum was tried
  on paper and reverted.
- A run is judged on its CURRENT stage: `evaluate --stage N`. The full-game held-out evaluation only means something
  once the curriculum reaches it (~6M steps).
- **Why:** commander_005 cloned full-game demos while training on one-zone games, and was judged on the full game
  hours of curriculum too early. commander_003/004 skipped the teacher + small-game stages after a large game change.

## 2026-09-27 — Opponent mix, cloning on demand, curriculum under --initialize-from

- `scriptedOpponentFraction = 0.35`: one random side of that share of self-play matches is the scripted commander.
  Pure self-play under fog collapsed (60% draws, no fights, no zone play).
- `train --bc` clones this build's demos in any session (default stays: fresh runs only).
- Initialised runs: curriculum lessons already passed by the lineage get `min_lesson_length 0` (they used to replay
  ~100 beginner matches first).

## 2026-09-27 — Commanders train under fog of war

- `RLTrainingSettings.fogOfWar = true`: the agent observes only what its side has spotted (+30 s memory). Team-wide
  strength and unit count stay exact (public on the HUD). The critic/reward stay fully informed.
- **Why:** an all-seeing policy would cheat against humans and never learn scouting, cover or ambush.
