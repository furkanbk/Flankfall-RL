# Unity side of the RL commander (reference only)

These are the C# scripts of the game's `Assets/Scripts/RL/` folder: the ML-Agents agent and everything
that defines what it sees, what it can do and what it is rewarded for. They depend on the private game
(units, armies, zones, battle outcome, fog of war, maps), so **they do not compile on their own**. They are
published so the agent definition behind the dataset and the models can be read exactly.

| File | Role |
|---|---|
| `RL/CommanderAgent.cs` | the ML-Agents `Agent`: one per army, writes observations, applies actions, masks illegal ones |
| `RL/CommanderObsLayout.cs` | the single definition of the observation and action layout; hashed into `obs_hash` |
| `RL/CommanderRewardShaper.cs` | terminal reward + potential-based shaping (RL-DESIGN §7) |
| `RL/MatchRunner.cs` | headless match loop: fixed-step clock, decision ticks, POCA groups per side, match end, canary mode |
| `RL/ScriptedCommander.cs`, `BaitAndFlankTeacher.cs`, `RaiderTeacher.cs` | scripted opponents / behaviour-cloning teachers (Rush, BaitAndFlank, Raider styles) |
| `RL/ZoneRandomizer.cs`, `MapAnalysis.cs`, `LoadoutGenerator.cs` | per-episode randomised, fairness-checked zone layouts and loadouts |
| `RL/RLTickContext.cs` | per-tick snapshot of the battle shared by all agents (computed once, not per army) |
| `RL/Telemetry/MatchLogger.cs`, `TrajectoryWriter.cs`, `TacticsTracker.cs` | the NDJSON match logs and gzip trajectories that become the dataset |
| `RL/TrainingProfile.cs`, `TrainingBootstrap.cs`, `RLRuntimeConfig.cs`, `RLTrainingSettings.cs` | headless training player setup and settings |
| `RL/RLFingerprint.cs`, `Editor/RLFingerprintBuilder.cs`, `Editor/RLBuild.cs` | content-hash fingerprints of sim/rules/obs/map and the immutable training-build pipeline |
| `RL/Editor/Tests/` | unit tests for reward shaping and tactics tracking |
