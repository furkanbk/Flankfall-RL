# Training lineage

Generated from each run's `run.json` (do not edit by hand — use `train.cmd note "…"` or `train --label/--note`). Newest run first. Steps are the run's own; *global* adds the ancestors' steps. Training-wide decisions (reward, curriculum, opponents) and their evidence: `DECISIONS.md`.

## commander_029 — `from-026-battery-defaults` *(current)*

- **Created:** 2026-10-19 14:53 · **Origin:** initialised from `commander_026` at its step 56,585
- **Game fingerprint:** sim `cf28de04fda1` · rules `f8a4dc40fcd9` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `cf28de04fda1-f8a4dc40fcd9-b4049a09`
- **Steps:** 145,297 (global 7,615,892)

**Why this run exists:** Branch from commander_026@56585 (last checkpoint before cloning 0.3 / entropy 0.02) on the current game: 2-gun battery for 10 coins, one-buyer OFF, cloning 0.1, beta 0.01. Tests whether the 027-028 decline came from the global knobs.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-19 14:53 | initialize +BC | 0 → 145,297 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-19 17:33 | 145,297 | authored, full game | 60-60-0 | 50% | hidden 12.5% · cover attacks 11.8% · flanks 3.12 · pincers 3.08 · pileup 1.15 | commander_029 after 2 h (from 026, battery, defaults) |
| 2026-10-19 18:00 | 145,297 | authored, full game vs raider | 65-55-0 | 54% | hidden 12.0% · cover attacks 11.3% · flanks 3.57 · pincers 3.8 · pileup 1.22 | commander_029 after 2 h (from 026, battery, defaults) |

## commander_028 — `one-buyer-per-side`

- **Created:** 2026-10-18 21:36 · **Origin:** initialised from `commander_027` at its step 176,553
- **Game fingerprint:** sim `74d9ce04c99b` · rules `1db34371fa6c` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `74d9ce04c99b-1db34371fa6c-b4049a09`
- **Steps:** 176,147 (global 7,823,295)

**Why this run exists:** Only the side's lowest-id army may buy (purchase mask); every army could buy before, so the side never saved up and bought ~98% artillery.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-18 21:36 | initialize +BC | 0 → 176,147 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-19 00:18 | 176,147 | authored, full game | 13-47-0 | 22% | hidden 13.6% · cover attacks 11.4% · flanks 2.58 · pincers 2.58 · pileup 1.27 | commander_028 after 2 h: one buyer per side |
| 2026-10-19 00:27 | 176,147 | authored, full game vs raider | 19-41-0 | 32% | hidden 11.5% · cover attacks 11.2% · flanks 2.53 · pincers 2.45 · pileup 1.33 | commander_028 after 2 h: one buyer per side |

## commander_027 — `artillery-battery-entropy`

- **Created:** 2026-10-18 17:39 · **Origin:** initialised from `commander_026` at its step 56,585
- **Game fingerprint:** sim `4484d066b736` · rules `70058bdaa4ff` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `4484d066b736-70058bdaa4ff-b4049a09`
- **Steps:** 176,553 (global 7,647,148)

**Why this run exists:** Artillery card 5 coins/1 gun -> 10 coins/2 guns (one battery, hex capacity 1x2); beta 0.01 -> 0.02; cloning 0.3. Policy bought artillery for ~99% of reinforcements and never saved up.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-18 17:39 | initialize +BC | 0 → 176,553 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-18 20:25 | 176,553 | authored, full game | 27-33-0 | 45% | hidden 13.2% · cover attacks 15.0% · flanks 3.22 · pincers 3.3 · pileup 1.2 | commander_027 after 2 h: artillery battery 10c/2 guns, beta 0.02, cloning 0.3 |
| 2026-10-18 20:38 | 176,553 | authored, full game vs raider | 26-34-0 | 43% | hidden 12.1% · cover attacks 12.5% · flanks 4.08 · pincers 4.27 · pileup 1.24 | commander_027 after 2 h: artillery battery 10c/2 guns, beta 0.02, cloning 0.3 |

## commander_026 — `artillery-spotted-only`

- **Created:** 2026-10-17 23:10 · **Origin:** initialised from `commander_025` at its step 228,612
- **Game fingerprint:** sim `4484d066b736` · rules `01ae438a50b2` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `4484d066b736-01ae438a50b2-230691c7`
- **Steps:** 56,585 (global 7,470,595)

**Why this run exists:** Guns only acquire/keep/fire at SPOTTED enemies (task AQ: reach 180 > sight 120 let them shell unseen blocks). Tests whether the artillery-only purchasing came from the leak.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-17 23:10 | initialize +BC | 0 → 56,585 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-18 15:00 | 56,585 | authored, full game | 28-32-0 | 47% | hidden 12.8% · cover attacks 10.6% · flanks 4.02 · pincers 3.77 · pileup 1.21 | commander_026 after 1 h, guns shell spotted enemies only (task AQ) |
| 2026-10-18 15:26 | 56,585 | authored, full game vs raider | 24-36-0 | 40% | hidden 13.1% · cover attacks 10.5% · flanks 3.42 · pincers 3.2 · pileup 1.26 | commander_026 after 1 h, guns shell spotted enemies only (task AQ) |

## commander_025 — `archers-true-range`

- **Created:** 2026-10-17 14:48 · **Origin:** initialised from `commander_024` at its step 43,173
- **Game fingerprint:** sim `a44e89259d4d` · rules `01ae438a50b2` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `a44e89259d4d-01ae438a50b2-230691c7`
- **Steps:** 228,612 (global 7,414,010)

**Why this run exists:** Archers shoot from their reach (task AP): in range = nearest visible member of the attacked army within reach (was: army centre within 0.7 x reach; AI-ordered archers could stall and never fire).

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-17 14:48 | initialize +BC | 0 → 83,752 | timeout |
| 2 | 2026-10-17 19:21 | resume +BC | 83,752 → 228,612 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-17 18:42 | 83,752 | authored, full game | 25-35-0 | 42% | hidden 13.0% · cover attacks 12.9% · flanks 3.95 · pincers 3.73 · pileup 1.28 | commander_025 after 1 h with archers at true range (task AP) |
| 2026-10-17 19:01 | 83,752 | authored, full game vs raider | 26-34-0 | 43% | hidden 12.8% · cover attacks 11.4% · flanks 4.3 · pincers 4.28 · pileup 1.21 | commander_025 after 1 h with archers at true range (task AP) |
| 2026-10-17 22:06 | 228,612 | authored, full game | 31-29-0 | 52% | hidden 13.1% · cover attacks 13.3% · flanks 4.03 · pincers 4.35 · pileup 1.3 | commander_025 after 3 h (sessions 1-2) |
| 2026-10-17 22:26 | 228,612 | authored, full game vs raider | 36-24-0 | 60% | hidden 12.9% · cover attacks 12.0% · flanks 3.97 · pincers 3.75 · pileup 1.3 | commander_025 after 3 h (sessions 1-2) |

## commander_024 — `archers-battlefield`

- **Created:** 2026-10-17 12:34 · **Origin:** initialised from `commander_023` at its step 324,913
- **Game fingerprint:** sim `0d124cffcca6` · rules `01ae438a50b2` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `0d124cffcca6-01ae438a50b2-230691c7`
- **Steps:** 43,173 (global 7,185,398)

**Why this run exists:** Archers battlefield level (task AO): archer card in roster, scripted commander engages at reach and buys balanced reinforcements; game changed since commander_023 (AK-AN).

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-17 12:34 | initialize +BC | 0 → 43,173 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-17 14:16 | 43,173 | authored, full game | 15-45-0 | 25% | hidden 12.8% · cover attacks 10.7% · flanks 3.45 · pincers 3.37 · pileup 1.31 | commander_024 first archers-battlefield baseline (1 h) |
| 2026-10-17 14:33 | 43,173 | authored, full game vs raider | 18-42-0 | 30% | hidden 12.6% · cover attacks 10.5% · flanks 3.9 · pincers 3.97 · pileup 1.32 | commander_024 first archers-battlefield baseline (1 h) |

## commander_023 — `phase-a-projected-race-wrace-0-22-wpoint`

- **Created:** 2026-10-14 17:25 · **Origin:** initialised from `commander_022` at its step 157,335
- **Game fingerprint:** sim `5a494ecbd649` · rules `2f5639a054e9` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `5a494ecbd649-2f5639a054e9-bea0c283`
- **Steps:** 324,913 (global 7,142,225)

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-14 17:25 | initialize | 0 → 0 | crash |
| 2 | 2026-10-14 17:30 | initialize +BC | 0 → 31,773 | timeout |
| 3 | 2026-10-14 23:08 | resume | 31,773 → 31,773 | crash |
| 4 | 2026-10-14 23:18 | resume +BC | 31,773 → 94,044 | timeout |
| 5 | 2026-10-15 09:12 | resume +BC | 94,044 → 187,059 | timeout |
| 6 | 2026-10-15 12:30 | resume | 187,059 → 187,059 | graceful |
| 7 | 2026-10-15 13:00 | resume +BC | 187,059 → 324,913 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-15 01:26 | 94,044 | authored, full game | 30-30-0 | 50% | hidden 13.5% · cover attacks 9.3% · flanks 1.78 · pincers 1.7 · pileup 1.3 | phase A interim (wRace 0.22), ~2.2 h |
| 2026-10-15 01:45 | 94,044 | authored, full game vs raider | 29-31-0 | 48% | hidden 12.7% · cover attacks 8.6% · flanks 1.65 · pincers 1.55 · pileup 1.33 | phase A interim (wRace 0.22), ~2.2 h |
| 2026-10-15 12:09 | 187,059 | authored, full game | 23-37-0 | 38% | hidden 12.7% · cover attacks 8.0% · flanks 1.67 · pincers 1.67 · pileup 1.37 |  |
| 2026-10-15 17:22 | 324,913 | authored, full game | 25-35-0 | 42% | hidden 13.0% · cover attacks 7.1% · flanks 1.45 · pincers 1.42 · pileup 1.33 |  |

## commander_022 — `back-to-bc-0-1-after-no-bc-ablation-15`

- **Created:** 2026-10-13 19:20 · **Origin:** initialised from `commander_020` at its step 939,388
- **Game fingerprint:** sim `41a1b1132caa` · rules `2f5639a054e9` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `41a1b1132caa-2f5639a054e9-bea0c283`
- **Steps:** 157,335 (global 6,817,312)

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-13 19:20 | initialize +BC | 0 → 12,388 | graceful |
| 2 | 2026-10-14 09:15 | resume +BC | 12,388 → 157,335 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-14 13:25 | 157,335 | authored, full game | 29-31-0 | 48% | hidden 13.4% · cover attacks 9.2% · flanks 1.68 · pincers 1.65 · pileup 1.41 |  |
| 2026-10-14 15:41 | 157,335 | authored, full game vs raider | 26-34-0 | 43% | hidden 13.5% · cover attacks 10.1% · flanks 2.02 · pincers 2.0 · pileup 1.34 | baseline: commander_022 vs Raider before training on it (unseen opponent) |

## commander_021 — `back-to-bc-after-no-bc-ablation-15`

- **Created:** 2026-10-13 18:50 · **Origin:** initialised from `commander_020` at its step 939,388
- **Game fingerprint:** sim `41a1b1132caa` · rules `2f5639a054e9` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `41a1b1132caa-2f5639a054e9-bea0c283`
- **Steps:** 0 (global 6,659,977)

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-13 18:50 | initialize +BC | 0 → 0 | graceful |

## commander_020 — `contested-200`

- **Created:** 2026-10-11 01:49 · **Origin:** initialised from `commander_018` at its step 417,843
- **Game fingerprint:** sim `41a1b1132caa` · rules `2f5639a054e9` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `41a1b1132caa-2f5639a054e9-bea0c283`
- **Steps:** 1,070,933 (global 6,791,522)

**Why this run exists:** Contested flags pay nobody, race to 200, 600 s clock, Z counts paying zones (kappa 0.4, wArmy 0.10, wPoints 0.22), scripted garrisons, zone obs slot 12 = paying. Decision 11.10.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-11 01:49 | initialize +BC | 0 → 30,384 | timeout |
| 2 | 2026-10-11 10:00 | resume +BC | 30,384 → 197,534 | timeout |
| 3 | 2026-10-11 14:24 | resume +BC | 197,534 → 322,030 | timeout |
| 4 | 2026-10-11 16:43 | resume +BC | 322,030 → 416,370 | timeout |
| 5 | 2026-10-11 19:46 | resume +BC | 416,370 → 541,887 | timeout |
| 6 | 2026-10-11 23:58 | resume +BC | 541,887 → 563,422 | timeout |
| 7 | 2026-10-12 09:11 | resume +BC | 563,422 → 751,567 | timeout |
| 8 | 2026-10-12 17:16 | resume +BC | 751,567 → 792,883 | timeout |
| 9 | 2026-10-13 09:40 | resume +BC | 792,883 → 939,388 | timeout |
| 10 | 2026-10-13 14:22 | resume | 939,388 → 1,023,077 | timeout |
| 11 | 2026-10-13 17:06 | resume | 1,023,077 → 1,070,933 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-11 14:22 | 197,534 | authored, full game | 26-34-0 | 43% | hidden 13.2% · cover attacks 10.0% · flanks 2.22 · pincers 2.3 · pileup 1.29 | First evaluation on the 11.10 rules (contested flags pay nobody, race to 200, scripted garrisons); step 197,534 |
| 2026-10-11 16:43 | 322,030 | authored, full game | 32-28-0 | 53% | hidden 12.6% · cover attacks 9.5% · flanks 1.62 · pincers 1.53 · pileup 1.33 | commander_020 after session 3 (step 322,030), new rules |
| 2026-10-11 19:26 | 416,370 | authored, full game | 24-36-0 | 40% | hidden 14.6% · cover attacks 8.6% · flanks 1.82 · pincers 1.9 · pileup 1.31 | commander_020 after session 4 (step 416,370) |
| 2026-10-11 23:43 | 541,887 | authored, full game | 24-36-0 | 40% | hidden 12.7% · cover attacks 9.1% · flanks 1.65 · pincers 1.58 · pileup 1.39 | commander_020 after session 5 (step 541,887), cloning 0.5 -> 0.1 |
| 2026-10-12 13:34 | 751,567 | authored, full game | 29-31-0 | 48% | hidden 13.5% · cover attacks 7.5% · flanks 1.72 · pincers 1.62 · pileup 1.38 |  |
| 2026-10-13 13:08 | 939,388 | authored, full game | 22-29-0 | 43% | hidden 14.0% · cover attacks 10.0% · flanks 1.25 · pincers 1.2 · pileup 1.42 |  |
| 2026-10-13 18:30 | 1,070,933 | authored, full game | 9-51-0 | 15% | hidden 13.3% · cover attacks 14.9% · flanks 1.58 · pincers 1.53 · pileup 1.25 |  |

## commander_019

- **Created:** 2026-10-10 12:16 · **Origin:** initialised from `commander_017` at its step 444,059
- **Game fingerprint:** sim `ad1298cf4bbe` · rules `c9225b980a04` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `ad1298cf4bbe-c9225b980a04-1d8ae018`
- **Steps:** 0 (global 5,302,746)

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-10 12:16 | initialize +BC | 0 → 0 | graceful |

## commander_018 — `wide-512`

- **Created:** 2026-10-09 13:17 · **Origin:** initialised from `commander_017` at its step 444,059
- **Game fingerprint:** sim `ad1298cf4bbe` · rules `c9225b980a04` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `ad1298cf4bbe-c9225b980a04-1d8ae018`
- **Steps:** 417,843 (global 5,720,589)

**Why this run exists:** Network widened 256->512 (function-preserving, verified) from commander_017@444059 after a 40% plateau vs scripted under two reward settings. Undo: train --from-checkpoint commander_017@444059 (256).

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-09 13:17 | initialize +BC | 0 → 10,297 | timeout |
| 2 | 2026-10-09 14:40 | resume +BC | 10,297 → 73,295 | timeout |
| 3 | 2026-10-10 12:21 | resume +BC | 73,295 → 272,154 | timeout |
| 4 | 2026-10-10 20:43 | resume +BC | 272,154 → 417,843 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-09 15:53 | 73,295 | authored, full game | 7-53-0 | 12% | hidden 16.8% · cover attacks 7.1% · flanks 1.87 · pincers 1.85 · pileup 1.41 | commander_018 (512) after 1.1h |
| 2026-10-10 20:42 | 272,154 | authored, full game | 22-38-0 | 37% | hidden 15.4% · cover attacks 7.8% · flanks 1.57 · pincers 1.52 · pileup 1.47 | 512 net after session 3 (step 272,154), training win rate vs scripted 31% |
| 2026-10-11 00:01 | 417,843 | authored, full game | 23-37-0 | 38% | hidden 15.5% · cover attacks 9.3% · flanks 1.42 · pincers 1.45 · pileup 1.49 | 512 net after session 4 (step 417,843); bar: >=45% to keep 512 |

## commander_017 — `zones-focus`

- **Created:** 2026-10-08 13:20 · **Origin:** initialised from `commander_016` at its step 668,586
- **Game fingerprint:** sim `ad1298cf4bbe` · rules `c9225b980a04` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `ad1298cf4bbe-c9225b980a04-1d8ae018`
- **Steps:** 444,059 (global 5,302,746)

**Why this run exists:** Plateau at ~40% vs scripted. Reward: wZones 0.4->0.45, wPoints 0.2->0.3, wArmy 0.25->0.15; scripted opponents 35%->50%; BC 0.5->0.2. Branched from the 45% eval checkpoint.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-08 13:20 | initialize +BC | 0 → 156,961 | timeout |
| 2 | 2026-10-08 17:13 | resume +BC | 156,961 → 219,812 | timeout |
| 3 | 2026-10-08 18:56 | resume +BC | 219,812 → 282,188 | timeout |
| 4 | 2026-10-09 09:31 | resume +BC | 282,188 → 444,059 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-08 16:01 | 156,961 | authored, full game | 19-41-0 | 32% | hidden 14.6% · cover attacks 11.7% · flanks 1.57 · pincers 1.48 · pileup 1.56 | commander_017 zones-focus after 2h (step 156961) |
| 2026-10-08 18:13 | 219,812 | authored, full game | 22-38-0 | 37% | hidden 15.0% · cover attacks 10.2% · flanks 1.52 · pincers 1.55 · pileup 1.56 | commander_017 zones-focus after 2.75h (session 2) |
| 2026-10-09 13:13 | 444,059 | authored, full game | 16-44-0 | 27% | hidden 15.0% · cover attacks 10.7% · flanks 1.63 · pincers 1.65 · pileup 1.54 | commander_017 zones-focus after 5.6h (step 444059) |

## commander_016 — `artillery-x2`

- **Created:** 2026-10-07 09:10 · **Origin:** initialised from `commander_015` at its step 301,022
- **Game fingerprint:** sim `ad1298cf4bbe` · rules `c9225b980a04` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `ad1298cf4bbe-c9225b980a04-1d8ae018`
- **Steps:** 907,325 (global 5,097,426)

**Why this run exists:** Artillery rebalance: attack 12->24, blast radius 7->14, card cost 10->5; demos re-recorded on this build

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-07 09:10 | initialize +BC | 0 → 157,100 | timeout |
| 2 | 2026-10-07 14:14 | resume +BC | 157,100 → 239,758 | timeout |
| 3 | 2026-10-07 15:57 | resume +BC | 239,758 → 376,008 | timeout |
| 4 | 2026-10-07 18:16 | resume +BC | 376,008 → 522,443 | timeout |
| 5 | 2026-10-07 22:30 | resume +BC | 522,443 → 668,586 | timeout |
| 6 | 2026-10-08 09:30 | resume +BC | 668,586 → 907,325 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-07 11:27 | 157,100 | authored, full game | 5-15-0 | 25% | hidden 15.7% · cover attacks 10.3% · flanks 1.45 · pincers 1.35 · pileup 1.35 | artillery-x2 after 2h bc (step 157100) |
| 2026-10-07 15:21 | 239,758 | authored, full game | 3-17-0 | 15% | hidden 16.1% · cover attacks 10.9% · flanks 1.55 · pincers 1.55 · pileup 1.42 | artillery-x2 after 3h bc (step 239758) |
| 2026-10-07 15:55 | 239,758 | authored, full game | 18-42-0 | 30% | hidden 15.1% · cover attacks 10.0% · flanks 1.65 · pincers 1.63 · pileup 1.5 | artillery-x2 step 239758, 60-match measurement |
| 2026-10-07 18:10 | 376,008 | authored, full game | 23-37-0 | 38% | hidden 16.0% · cover attacks 14.1% · flanks 1.37 · pincers 1.38 · pileup 1.49 | commander_016 after 5h bc (step 376008) |
| 2026-10-07 20:32 | 522,443 | authored, full game | 19-41-0 | 32% | hidden 16.9% · cover attacks 11.3% · flanks 1.68 · pincers 1.68 · pileup 1.48 | commander_016 after 7h bc (step 522443) |
| 2026-10-08 00:47 | 668,586 | authored, full game | 27-33-0 | 45% | hidden 16.2% · cover attacks 13.1% · flanks 1.87 · pincers 1.75 · pileup 1.5 | commander_016 after 9h bc (step 668586) |
| 2026-10-08 13:01 | 907,325 | authored, full game | 11-49-0 | 18% | hidden 19.4% · cover attacks 12.8% · flanks 1.4 · pincers 1.35 · pileup 1.34 | commander_016 after 12h bc (step 907325) |

## commander_015 — `points-race`

- **Created:** 2026-10-06 17:37 · **Origin:** initialised from `commander_014` at its step 278,972
- **Game fingerprint:** sim `ad1298cf4bbe` · rules `19833e9d3717` · obs `9137b07e967e` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `ad1298cf4bbe-19833e9d3717-ffa2211c`
- **Steps:** 301,022 (global 4,190,101)

**Why this run exists:** Win rule: victory-points race (1/zone/s, first to 100) replaces all-zones instant win; income x4 + base/N per zone; points in obs slots 2-3; Phi += 0.2*points lead, weights rebalanced

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-06 17:37 | initialize | 0 → 62,890 | timeout |
| 2 | 2026-10-06 18:57 | resume +BC | 62,890 → 156,190 | timeout |
| 3 | 2026-10-06 22:49 | resume | 156,190 → 217,850 | timeout |
| 4 | 2026-10-07 00:07 | resume +BC | 217,850 → 301,022 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-06 21:07 | 156,190 | authored, full game | 2-18-0 | 10% | hidden 12.2% · cover attacks 14.3% · flanks 2.65 · pincers 2.65 · pileup 1.48 | points-race after 2 sessions (step 156190) |
| 2026-10-07 01:15 | 301,022 | authored, full game | 4-16-0 | 20% | hidden 12.5% · cover attacks 8.2% · flanks 2.1 · pincers 2.15 · pileup 1.72 | points-race after 4 sessions (step 301022, s4 with bc) |

## commander_014

- **Created:** 2026-10-05 09:38 · **Origin:** initialised from `commander_013` at its step 250,303
- **Game fingerprint:** sim `1942e225c73a` · rules `5405d4cc10b4` · obs `dc1802a742c6` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `1942e225c73a-5405d4cc10b4-286c1a20`
- **Steps:** 278,972 (global 3,889,079)

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-05 09:38 | initialize | 0 → 278,972 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-05 12:03 | 278,972 | authored, full game | 1-19-0 | 5% | hidden 19.1% · cover attacks 17.6% · flanks 1.4 · pincers 1.35 · pileup 1.14 |  |

## commander_013

- **Created:** 2026-10-04 18:18 · **Origin:** initialised from `commander_012` at its step 165,111
- **Game fingerprint:** sim `b3d3d849011a` · rules `4e6bfc846ced` · obs `dc1802a742c6` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `b3d3d849011a-4e6bfc846ced-a61befe4`
- **Steps:** 250,303 (global 3,610,107)

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-04 18:18 | initialize | 0 → 105,105 | timeout |
| 2 | 2026-10-04 21:36 | resume +BC | 105,105 → 250,303 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-04 19:35 | 105,105 | authored, full game | 5-15-0 | 25% | hidden 13.6% · cover attacks 11.9% · flanks 4.8 · pincers 5.15 · pileup 1.72 |  |
| 2026-10-04 23:44 | 250,303 | authored, full game | 1-19-0 | 5% | hidden 20.0% · cover attacks 15.8% · flanks 1.85 · pincers 1.8 · pileup 1.63 |  |

## commander_012 — `bait-flank-teacher`

- **Created:** 2026-10-02 14:21 · **Origin:** initialised from `commander_011` at its step 279,141
- **Game fingerprint:** sim `ebc415f2de20` · rules `eb60d092b3b0` · obs `afa157f61815` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `ebc415f2de20-eb60d092b3b0-64137865`
- **Steps:** 165,111 (global 3,359,804)

**Why this run exists:** Initialised from commander_011 (step 279,141). New: second scripted style BaitAndFlank (beat Rush 58-42 at stage 1) - demos 1:1 rush/bait, scripted opponent (35% of games) 1:1 rush/bait. Tactics metrics in match_end. BC 0.1 constant.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-02 14:21 | initialize +BC | 0 → 72,038 | timeout |
| 2 | 2026-10-02 17:18 | resume +BC | 72,038 → 165,111 | graceful |
| 3 | 2026-10-04 17:20 | resume +BC | 165,111 → 165,111 | graceful |

## commander_011 — `friendly-orders`

- **Created:** 2026-10-01 19:00 · **Origin:** initialised from `commander_010` at its step 2,482,630
- **Game fingerprint:** sim `37b4b36171ff` · rules `eb60d092b3b0` · obs `afa157f61815` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `37b4b36171ff-eb60d092b3b0-64137865`
- **Steps:** 279,141 (global 3,194,693)

**Why this run exists:** Initialised from commander_010 (step 2,482,630, global ~2.92M). New: teammates' orders in force observed in friendly army entries (reserved slots 17-22, shape unchanged). BC 0.1 constant on re-recorded demos. Stage 1.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-10-01 19:00 | initialize +BC | 0 → 49,447 | timeout |
| 2 | 2026-10-01 21:27 | resume +BC | 49,447 → 80,334 | graceful |
| 3 | 2026-10-02 09:09 | resume +BC | 80,334 → 279,141 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-10-02 13:56 | 279,141 | random, stage 1 (200 s, budget 50, zones 3) | 50-50-0 | 50% | hidden 3.1% · cover attacks 2.0% · flanks 2.69 · pincers 2.56 · pileup 1.43 | tactics baseline before specialist teachers |

## commander_010 — `branch432k-bc02`

- **Created:** 2026-09-28 21:32 · **Origin:** initialised from `commander_009` at its step 432,922
- **Game fingerprint:** sim `e7c282804dbe` · rules `eb60d092b3b0` · obs `e5f26838eee3` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `e7c282804dbe-eb60d092b3b0-64137865`
- **Steps:** 2,482,630 (global 2,915,552)

**Why this run exists:** Branch of commander_009 at step 432,922 (stage-0 eval 52 pct, level with the teacher), taken from backup rl-backup-20260928-182349. Session 3 of commander_009 without BC fell to 15 pct, so this keeps a WEAKER constant cloning pull (strength 0.2 instead of 0.5) to stay anchored while leaving room to surpass the teacher. Judge on stage 0 vs 52 pct.

**Journal**

- 2026-09-28 23:51 — Session 1 (BC 0.2, 278k steps, global 711k): stage-0 eval 18W 22L (45 pct) vs parent's 52 pct at the branch point - within 40-game noise (about +-8 pct). Stable, unlike the no-BC session (15 pct): orders move 71 / hold 16 / attack 11 / retreat 2 pct, first MOVE 100 pct. Training games vs scripted flat at 43-45 pct over ~800 games (parent at BC 0.5: ~40 pct). Plateau near teacher level; 0.2 anchors fine.
- 2026-09-29 09:07 — Session 2: resumed with BC strength 0.1 (was 0.2) - held stably at 0.2, try a weaker pull toward surpassing the teacher. Revert to 0.2 if training-game win rate vs scripted falls. Evaluate with --stage 0 --matches 100.
- 2026-09-29 11:31 — Session 2 (BC 0.1, 279k to 579k steps, global 1.01M): stage-0 eval 50W 50L (50 pct, 100 games, about +-10 pct at 95 pct) vs 45 pct/40 games at BC 0.2 - level with the teacher, no regression. Training games vs scripted flat at ~44 pct over 882 games (session 1 at BC 0.2: ~44 pct over 803). Weaker pull held; still a stage-0 plateau at teacher level. Next: keep BC 0.1 until the curriculum leaves stage 0 (~2M global).
- 2026-09-29 16:16 — Session 3 (BC 0.1, 579k to 1,224,504 steps, global ~1.66M): supervisor process died silently ~15:08 local (last status update; no system event); the orphaned trainer kept training past the 15:46 deadline until stopped via the stop file at 16:10 (final checkpoint 1224504, graceful). Ingested + backed up manually. Training games vs scripted flat at ~43 pct over ~1,870 games. No eval yet.
- 2026-09-30 12:50 — Session 5 (BC 0.1, 1,460,936 to 1,801,670, global 2.23M): curriculum moved to stage 1 (200 s, three zones, budget 50) at step ~1,567k (~48 min in). Training games vs scripted per half hour: 46 (stage 0) then 40, 31, 35, 35, 40 pct - the expected drop on the new stage, recovering in the last half hour. Games are longer: ~50 per half hour vs ~230; 1,815 steps/min (was ~2,600).
- 2026-09-30 17:26 — Session 6 (BC 0.1, 1,801,670 to 2,060,338, global 2.49M), all stage 1: training games vs scripted 44, 36, 33 pct per hour (244 games, ~35 pct overall; stage-0 plateau was ~44). Throughput down to ~1,580 steps/min (dips near 1,000); launcher warns checkpoint_interval 20000 is now 15-20 min apart.
- 2026-09-30 17:41 — Stage-1 baseline eval at step 2,060,338 (global 2.49M): 50W 50L (50 pct, 100 games, about +-10 pct) - level with the scripted teacher on its first stage-1 evaluation, despite ~35 pct in training games (those include tougher self-play context and are small samples). Policy wins: 21 all zones, 21 army destroyed, 8 on time. Scripted wins: 36 all zones, 10 army destroyed, 4 on time - the scripted zone rush is still what beats it.
- 2026-09-30 17:41 — Correction to the previous note: the gap between the stage-1 eval (50 pct) and the stage-1 training games vs scripted (~35 pct over 244) is not explained yet; the 'tougher context' remark was a guess.
- 2026-10-01 11:14 — Session 9 (BC 0.1, 2,060,338 to 2,256,205, global 2.69M), stage 1, clean timeout stop: training games vs scripted 38 pct (193 games; session 6: ~35 pct over 244). ~1,500 steps/min. Sessions 7 and 8 were launcher failures (supervisor died at startup; stop ignored during startup, tree killed) - no steps lost.
- 2026-10-01 15:28 — Session 10 (BC 0.1, 2,256,205 to 2,482,630, global ~2.92M), stage 1, clean timeout: training games vs scripted 41 pct (207 games; sessions 6/9: ~35/38 pct). ~1,900-2,000 steps/min.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-09-28 21:32 | initialize +BC | 0 → 278,153 | timeout |
| 2 | 2026-09-29 09:07 | resume +BC | 278,153 → 578,855 | timeout |
| 3 | 2026-09-29 11:46 | resume +BC | 578,855 → 1,224,504 | crash |
| 4 | 2026-09-29 16:18 | resume +BC | 1,224,504 → 1,460,936 | graceful |
| 5 | 2026-09-30 09:39 | resume +BC | 1,460,936 → 1,801,670 | timeout |
| 6 | 2026-09-30 12:58 | resume +BC | 1,801,670 → 2,060,338 | timeout |
| 7 | 2026-09-30 18:56 | resume +BC | 2,060,338 → 2,060,338 | crash |
| 8 | 2026-09-30 19:55 | resume +BC | 2,060,338 → 2,060,338 | crash |
| 9 | 2026-10-01 09:07 | resume +BC | 2,060,338 → 2,256,205 | timeout |
| 10 | 2026-10-01 13:25 | resume +BC | 2,256,205 → 2,482,630 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-09-28 23:50 | 278,153 | random, stage 0 (120 s, budget 30, zones 1) | 18-22-0 | 45% |  |  |
| 2026-09-29 11:31 | 578,855 | random, stage 0 (120 s, budget 30, zones 1) | 50-50-0 | 50% |  |  |
| 2026-09-30 17:40 | 2,060,338 | random, stage 1 (200 s, budget 50, zones 3) | 50-50-0 | 50% |  |  |

## commander_009 — `fresh-bc-aligned`

- **Created:** 2026-09-28 15:06 · **Origin:** **FRESH** (random weights)
- **Game fingerprint:** sim `e7c282804dbe` · rules `eb60d092b3b0` · obs `e5f26838eee3` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `e7c282804dbe-eb60d092b3b0-64137865`
- **Steps:** 659,490 (global 659,490)

**Why this run exists:** First run with aligned demo labels (rl/demo_fix.py: ML-Agents records obs_t with action_t-1). Constant BC 0.5, beta 0.01, bush-cover observations kept from earlier 28.09 decisions. Expect first order MOVE and HOLD near the teacher's ~37 pct; judge on stage 0.

**Journal**

- 2026-09-28 16:11 — Aligned demo labels confirmed the root cause: stage-0 eval 17W 23L (42 pct; scripted vs itself ~50 pct), first order MOVE 100 pct, orders move 65 / hold 17 / attack 16 / retreat 2 pct. Wins: 9 all zones held, 7 army destroyed, 1 on time. Previous cloning runs: 0-1 wins of 40.
- 2026-09-28 18:39 — After session 2 (433k steps): stage-0 eval 21W 19L (52 pct, was 42 pct at 135k) - level with the scripted teacher (~50 pct vs itself). Wins: 15 zones, 6 army destroyed. Orders move 69 / hold 21 / attack 9 / retreat 2 pct, first MOVE 100 pct. Training games vs scripted flat at ~40 pct through session 2 - likely the constant BC pull; next: a session with --no-bc.
- 2026-09-28 21:03 — Session 3 WITHOUT behaviour cloning (433k to 659k steps): stage-0 eval fell 52 pct to 15 pct (6W 34L). First-order MOVE 100 to 83 pct, HOLD 21 to 28 pct, retreat 2 to 6 pct; scripted took the zone in 31 of 40. Training games vs scripted fell 43 to 33 pct across the session. Removing BC entirely was premature; the step-432922 state (52 pct) survives in backup rl-backup-20260928-182349 and as pool ONNX.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-09-28 15:06 | fresh +BC | 0 → 134,537 | timeout |
| 2 | 2026-09-28 16:22 | resume +BC | 134,537 → 432,922 | timeout |
| 3 | 2026-09-28 18:47 | resume | 432,922 → 659,490 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-09-28 16:11 | 134,537 | random, stage 0 (120 s, budget 30, zones 1) | 17-23-0 | 42% |  |  |
| 2026-09-28 18:39 | 432,922 | random, stage 0 (120 s, budget 30, zones 1) | 21-19-0 | 52% |  |  |
| 2026-09-28 21:03 | 659,490 | random, stage 0 (120 s, budget 30, zones 1) | 6-34-0 | 15% |  |  |

## commander_008 — `fresh-bc-const-bushes`

- **Created:** 2026-09-28 11:02 · **Origin:** **FRESH** (random weights)
- **Game fingerprint:** sim `e7c282804dbe` · rules `eb60d092b3b0` · obs `e5f26838eee3` (vec300|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `e7c282804dbe-eb60d092b3b0-64137865`
- **Steps:** 143,694 (global 143,694)

**Why this run exists:** Fresh run after the 28.09 decision: constant behaviour cloning (strength 0.5, kept on resume), entropy bonus 0.01, bush_cover terrain feature + self_concealed_frac (vec300). HOLD kept as an action. Judge on stage 0 and watch HOLD share / first-order MOVE rate.

**Journal**

- 2026-09-28 15:05 — Stage-0 eval 0W 40L; HOLD 35 to 75 pct in training, 95 pct in eval, first-order MOVE 1 pct. Constant BC did not help. ROOT CAUSE found with this checkpoint on the demos: ML-Agents demo labels are one step late (obs_t stored with action_t-1). Recorded match-start labels were HOLD 100 pct while the teacher moved 144/145; the model reproduced them (P(HOLD)=0.96). Fixed in rl/demo_fix.py (DECISIONS.md 28.09 ROOT CAUSE).

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-09-28 11:02 | fresh +BC | 0 → 143,694 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-09-28 12:46 | 143,694 | random, stage 0 (120 s, budget 30, zones 1) | 0-40-0 | 0% |  |  |

## commander_007 — `fresh-staged-bc-tiebreak`

- **Created:** 2026-09-28 09:15 · **Origin:** **FRESH** (random weights)
- **Game fingerprint:** sim `6fa95b521638` · rules `eb60d092b3b0` · obs `b29f5cad7316` (vec239|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `6fa95b521638-eb60d092b3b0-64137865`
- **Steps:** 137,314 (global 137,314)

**Journal**

- 2026-09-28 10:54 — Diagnosis 28.09 (vs its stage-0 eval 1W 39L): not a reward bug (reward sign correct incl. swapped sides) and not a failure to imitate (BC loss 1.34 to 0.37; when it moves, 87 pct of moves point at the zone). It stops moving: first order of a match HOLD 135/142 (scripted MOVE 144/145); HOLD 33 pct to 82-86 pct across the session as the BC pull annealed to 0 over 150k steps and entropy collapsed 5.6 to 1.0. A move reaches at most 4 hexes and HOLD only continues it, so held armies stop short. In self-play, moving early won 47 pct vs 37 pct - the drift is optimisation, not incentive. The 0.2 tiebreak (commander_006 fix) did not stop it. Decision (runs/DECISIONS.md): constant BC + beta 0.01 + bush-cover observations; next run fresh.
- 2026-09-28 15:05 — Correction 28.09: the diagnosis above (BC annealing + entropy collapse) was wrong. Root cause: ML-Agents demo labels one step late, so cloning taught repeat-your-last-order and a fresh army starts with HOLD. See DECISIONS.md ROOT CAUSE entry and commander_008.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-09-28 09:15 | fresh +BC | 0 → 137,314 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-09-28 10:24 | 137,314 | random, stage 0 (120 s, budget 30, zones 1) | 1-39-0 | 2% |  |  |

## commander_006 — `fresh-staged-bc`

- **Created:** 2026-09-28 01:59 · **Origin:** **FRESH** (random weights)
- **Game fingerprint:** sim `245bccee391e` · rules `eb60d092b3b0` · obs `b29f5cad7316` (vec239|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `245bccee391e-eb60d092b3b0-64137865`
- **Steps:** 83,159 (global 83,159)

**Why this run exists:** FRESH START following RL-DESIGN 3.5: stage 1 = behaviour cloning of scripted demos recorded at each curriculum stage (half short one-zone games); stage 2 = short/small/one-zone self-play (35 pct scripted opponents); original curriculum pacing. Judge on the current stage (evaluate --stage 0), not the full game.

**Journal**

- 2026-09-28 02:40 — Stage-0 eval 0W 40L (hold 98% of orders); scripted Red wins 50% on the same settings. Cause: self-play games mostly ran to the 120 s clock and the tiebreak paid a FULL win for higher army value, so the policy drifted from the demos (46% move) to 94% HOLD. Decision (runs/DECISIONS.md): time-limit tiebreaks on army value/damage pay 0.2 from the next run.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-09-28 01:59 | fresh +BC | 0 → 83,159 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-09-28 02:32 | 83,159 | random, stage 0 (120 s, budget 30, zones 1) | 0-40-0 | 0% |  | after 30 min, stage-matched BC |

## commander_005 — `fresh-bc-fog`

- **Created:** 2026-09-28 00:37 · **Origin:** **FRESH** (random weights)
- **Game fingerprint:** sim `a274169fa448` · rules `eb60d092b3b0` · obs `b29f5cad7316` (vec239|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `a274169fa448-eb60d092b3b0-64137865`
- **Steps:** 145,569 (global 145,569)

**Why this run exists:** FRESH START (random weights) on the fog-of-war build: behaviour cloning of 699 scripted demos (fog) + 35% scripted opponents in self-play. Chosen over continuing commander_004: ~4M steps of all-seeing, old-rules habits scored 0% after 3 h of retraining. Old runs kept for reference.

**Journal**

- 2026-09-28 01:44 — Eval 0W 40L (hold 88 pct of orders, scripted takes all zones in ~55 s). Checks: (1) the eval layout is fair - scripted-vs-scripted on it, Red wins 5/12 (42 pct); (2) BC does fit the demos (pretraining loss 1.37 to 0.37) but the demos are full games while a fresh run trains on the beginner lesson (120 s, small army, one zone) until progress 0.04 = 2M steps (~14 h at 2.4k steps/min), so it has never played the full game it is evaluated on; (3) entropy collapsed 5.6 to 1.2 in 120k steps.
- 2026-09-28 01:58 — Superseded by a fresh run that follows RL-DESIGN 3.5 properly: teacher demos recorded AT the curriculum stages (half short one-zone games), original curriculum pacing kept, progress judged per stage (evaluate --stage). This run cloned full-game demos only and was judged on the full game too early.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-09-28 00:37 | fresh +BC | 0 → 145,569 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-09-28 01:42 | 145,569 | authored | 0-40-0 | 0% |  | after 1 h fresh BC + scripted mix (beginner curriculum) |

## commander_004 — `fog-mix-bc`

- **Created:** 2026-09-27 23:21 · **Origin:** initialised from `commander_003` at its step 241,367
- **Game fingerprint:** sim `a274169fa448` · rules `eb60d092b3b0` · obs `b29f5cad7316` (vec239|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `a274169fa448-eb60d092b3b0-64137865`
- **Steps:** 93,583 (global 4,037,501)

**Why this run exists:** Initialised from commander_003: 35% of self-play matches against the scripted commander (random side) + behaviour cloning (strength 0.5) of 699 scripted demos recorded under fog, 1 h.

**Journal**

- 2026-09-28 00:26 — Result: fights/deaths/zone captures came back in training games (9.2 fights, 36 deaths, 1.0 zone flips per match; draws 15%), but evaluation 0W 40L — the policy holds (86% of orders) while the scripted cavalry takes all three zones in ~58 s. Decision: start a FRESH run bootstrapped by behaviour cloning instead of undoing ~4M steps of all-seeing, old-rules habits.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-09-27 23:21 | initialize | 0 → 93,583 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-09-28 00:26 | 93,583 | authored | 0-40-0 | 0% |  | after 1 h mix + BC |

## commander_003 — `fog-selfplay`

- **Created:** 2026-09-27 19:52 · **Origin:** initialised from `commander_002` at its step 2,520,445
- **Game fingerprint:** sim `8d598c885d5a` · rules `eb60d092b3b0` · obs `b29f5cad7316` (vec239|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `8d598c885d5a-eb60d092b3b0-64137865`
- **Steps:** 241,367 (global 3,943,918)

**Why this run exists:** Initialised from commander_002 on the new build: fog of war for the commanders (spotted enemies only + 30 s memory), new combat rules since 22.09, battle shocks, army Flanked/Surrounded, artillery x2, one-interceptor rule. Pure self-play.

**Journal**

- 2026-09-27 20:14 — Session 1 (20 min) trained entirely on beginner curriculum lessons (120 s, small army, one zone): launcher bug — lessons already passed by the lineage kept min_lesson_length 100. Fixed in supervisor.apply_lineage.
- 2026-09-27 22:35 — Failed: under fog pure self-play collapsed — Attack 0% of orders (was 40%; it needs a KNOWN enemy), fights per match 43.9 -> 0.1, 60% draws. The scripted zone rush wins every evaluation in ~57 s. Pure self-play cannot show the policy a threat its own copies never make.

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-09-27 19:52 | initialize | 0 → 42,005 | timeout |
| 2 | 2026-09-27 20:33 | resume | 42,005 → 241,367 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-09-27 20:14 | 42,005 | authored | 0-20-0 | 0% |  | after 20 min (beginner lessons) |
| 2026-09-27 22:35 | 241,367 | authored | 0-40-0 | 0% |  | after 2 h fog self-play |

## commander_002 — `selfplay-nofog-oldrules`

- **Created:** 2026-09-22 16:45 · **Origin:** initialised from `commander_001` at its step 1,182,106
- **Game fingerprint:** sim `03ff9dfd3f3e` · rules `c196b1fe1a3e` · obs `8be13aa1ea13` (vec239|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `03ff9dfd3f3e-c196b1fe1a3e-3916774d`
- **Steps:** 2,520,445 (global 3,702,551)

**Why this run exists:** Continued commander_001 on the 22.09 ruleset (infantry 3 HP, cavalry speed 22, charge bonus 2.0x), all-seeing (no fog of war).

**Journal**

- 2026-09-27 19:50 — Superseded: the game changed a lot since this build (combat balance since 22.09, battle shocks with per-unit immunity, army-level Flanked/Surrounded, double-size artillery, one-interceptor rule) and commanders now play under FOG OF WAR. Its skill came almost entirely from killing armies it could always see (0.2 zone captures per match). On the new build it scores 15% (was 35%).

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-09-22 16:45 | initialize | 0 → 20,548 | graceful |
| 2 | 2026-09-22 16:51 | resume | 20,548 → 484,485 | timeout |
| 3 | 2026-09-22 20:00 | resume | 484,485 → 638,620 | timeout |
| 4 | 2026-09-22 23:00 | resume | 638,620 → 793,149 | timeout |
| 5 | 2026-09-23 09:14 | resume | 793,149 → 1,031,586 | timeout |
| 6 | 2026-09-23 11:32 | resume | 1,031,586 → 1,099,227 | timeout |
| 7 | 2026-09-23 13:22 | resume | 1,099,227 → 1,140,933 | graceful |
| 8 | 2026-09-23 13:49 | resume | 1,140,933 → 1,213,234 | timeout |
| 9 | 2026-09-23 15:19 | resume | 1,213,234 → 1,296,266 | timeout |
| 10 | 2026-09-23 17:48 | resume | 1,296,266 → 1,551,580 | timeout |
| 11 | 2026-09-23 20:06 | resume | 1,551,580 → 1,613,524 | timeout |
| 12 | 2026-09-24 09:11 | resume | 1,613,524 → 1,900,422 | timeout |
| 13 | 2026-09-24 11:13 | resume | 1,900,422 → 2,004,348 | timeout |
| 14 | 2026-09-24 13:24 | resume | 2,004,348 → 2,128,586 | timeout |
| 15 | 2026-09-24 14:58 | resume | 2,128,586 → 2,252,151 | timeout |
| 16 | 2026-09-24 16:59 | resume | 2,252,151 → 2,520,445 | timeout |

**Evaluations** (policy vs the fixed scripted commander)

| date | step | layout | W-L-D | win rate | tactics (policy) | note |
|---|---|---|---|---|---|---|
| 2026-09-23 17:42 | ? | authored | 7-13-0 | 35% |  | old game, no fog |
| 2026-09-23 18:40 | ? | authored | 3-17-0 | 15% |  | old game, no fog |
| 2026-09-24 19:44 | 2,520,445 | authored | 7-13-0 | 35% |  | old game, no fog |
| 2026-09-27 19:50 | 2,520,445 | authored | 3-17-0 | 15% |  | same checkpoint on the NEW build (new rules + fog) — the measured drop |

## commander_001 — `first-selfplay`

- **Created:** 2026-09-21 22:57 · **Origin:** **FRESH** (random weights)
- **Game fingerprint:** sim `7f5f4ae0502d` · rules `c196b1fe1a3e` · obs `8be13aa1ea13` (vec239|armies16x24|zones8x20|act4,61,4,5)
- **Build:** `7f5f4ae0502d-c196b1fe1a3e-407d3e0a`
- **Steps:** 1,182,106 (global 1,182,106)

**Why this run exists:** First run: self-play from random weights on the original ruleset, no fog (the commander saw every enemy).

**Sessions**

| # | started | mode | steps | stop |
|---|---|---|---|---|
| 1 | 2026-09-21 22:57 | fresh | 0 → 93,680 | timeout |
| 2 | 2026-09-22 00:05 | resume | 93,680 → 93,680 | crash |
| 3 | 2026-09-22 09:05 | resume | 93,680 → 604,833 | timeout |
| 4 | 2026-09-22 12:33 | resume | 604,833 → 1,182,106 | timeout |

