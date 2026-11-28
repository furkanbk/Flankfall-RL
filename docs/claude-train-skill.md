---
name: train
description: Run, monitor, stop, evaluate or inspect the RL commander training for this strategy game. Use when the user says things like "train for 2 hours", "continue training", "how's training going?", "stop training", "evaluate the model", "what changed since the last run?", "record demonstrations", or asks about training runs, checkpoints, Elo, or the telemetry database.
---

# RL training — operating the launcher

Everything goes through one command, run from the project root:

```
Training\train.cmd <command>
```

The launcher makes every decision itself (resume vs new run, checkpoint cadence, graceful stop). **Never
reimplement that logic, never call `mlagents-learn` directly, and never delete anything under
`training/results`, `training/pool` or `training/runs`.** Read `training/README.md` for the layout and
`docs/RL-DESIGN.md` §10 for the reasoning.

## Phrase → command

| The user says | Run |
|---|---|
| "train for N hours" / "continue training" | `Training\train.cmd train --hours N` |
| "status" / "how's training going?" | `Training\train.cmd status` |
| "stop training" | `Training\train.cmd stop` |
| "start a fresh run from scratch" | `Training\train.cmd train --hours N --fresh` (ask for N if not given) |
| "evaluate the latest model (on the held-out map)" | `Training\train.cmd evaluate` (60 matches by default; 20 swings ±~20 points) |
| "what changed since the last run?" | `Training\train.cmd diff` |
| "record demonstrations" | `Training\train.cmd record-demos --matches 40 --procs 4` |
| "stop behaviour cloning" / "train without the demos" | `Training\train.cmd train --hours N --no-bc` (a run that started by cloning keeps cloning on every resume otherwise) |
| "weaker/stronger behaviour cloning" | `Training\train.cmd train --hours N --bc-strength X` (later resumes keep X) |
| "go back to step S of run R" / "branch from that checkpoint" | `Training\train.cmd train --hours N --from-checkpoint R@S --bc --label …` (new run; the `.pt` may come from a backup zip) |
| "widen / enlarge the network to N" | `Training\train.cmd train --hours H --from-checkpoint RUN@STEP --widen N --bc --label …` (function-preserving, verified; refuses if the widened net does not reproduce the original) |
| "go back to the 256 network" / "undo the widening" | `Training\train.cmd train --hours H --from-checkpoint commander_017@444059 --bc` (new 256 run from the kept checkpoint; also in `training/checkpoints_keep/`) |
| "is everything set up?" | `Training\train.cmd doctor` |
| "load the logs into the database" | `Training\train.cmd ingest` |
| "update the report / thesis page" | `Training\train.cmd report`, then republish (see "Keep the thesis report page current") |
| "back up the training" / "backup now" | `Training\train.cmd backup` (also automatic after every session) |
| "restore from backup" | `Training\train.cmd restore` (refuses to overwrite; add `--force` only after the user confirms) |

## How to handle `train`

1. Run it. It returns within seconds — the session runs **detached** in the background and survives this
   Claude session. Do not wait for it, do not poll it in a loop, do not run it with a long timeout.
2. **Exit code 3 = the game changed and a new run needs confirmation.** The output lists the diff
   (e.g. `Cavalry.moveSpeed 12.0 → 14.0`). Show the user those lines verbatim and ask whether to
   proceed — the diff exists so a human can spot an unintended change (a typo'd stat) before hours of
   training. Only after a clear yes, re-run with `--yes`.
3. Exit code 2 = preflight failed (e.g. gamma mismatch between YAML and Unity, no build). Report the
   listed reasons; do not "fix" them by editing configs unless the user asks.
4. "No training build" → the user must build in Unity: **Tools ▸ RL ▸ Build Training Player** (or do it via
   Unity-MCP `execute_menu_item`, pinning the instance first with `set_active_instance`).
5. Relay the start summary (run, session, step, Elo, stop time) in a line or two.

## Keep the thesis report page current (user request, 07.10)

The user presents this project as a data-science thesis from one published page, **"Flankfall RL Commander"**:
https://claude.ai/artifact/KQ8bEeuzThQKU5fNHEsqz5 . It is built from the database by `training/rl/report.py`
(template `training/report/thesis_template.html` → `training/report/flankfall_thesis.html`).

- The supervisor rebuilds the file after every training session (its end-of-session note says "report rebuilt").
- **After every finished training session and after every `evaluate`**, before reporting results to the user:
  1. run `Training\train.cmd report` (ingests anything new, including evaluation matches, then rebuilds the file);
  2. publish `training/report/flankfall_thesis.html` with the Artifact tool, passing
     `url: https://claude.ai/artifact/KQ8bEeuzThQKU5fNHEsqz5` (read it first if this conversation has not), so the
     link stays the same — never create a second page;
  3. mention in one line that the report page is updated.
- To change the page's layout or text, edit the TEMPLATE, never the generated file, then run `report` and publish.

## Things to tell the user when relevant

- Keep the machine awake; closing the laptop loses at most ~10–15 min (one checkpoint interval).
- Early self-play **Elo is not a skill measure** (it rates the policy against its own snapshots). The
  absolute curve is `evaluate` (policy vs the fixed scripted commander on the authored, never-trained layout).
- If the game changed (code, rules or observations), a new build is needed before training picks it up.
- If Docker Desktop is not running, training still works; logs are ingested later with `ingest`.
