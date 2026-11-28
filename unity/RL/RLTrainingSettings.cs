using System;
using UnityEngine;

/// <summary>
/// RLTrainingSettings — every tunable of the RL training environment, in one asset
/// (<c>Assets/Data/RL/RLTrainingSettings.asset</c>, created by Tools ▸ RL ▸ Create Training Assets).
///
/// WHAT LIVES HERE AND WHY ONE PLACE. The simulation clock, the reward, the zone randomiser, loadouts
/// and logging all have to agree with each other AND with the Python trainer config (gamma, the frame
/// rate in engine_settings). One asset means one thing to read, one thing the fingerprint hashes, and
/// one thing the launcher cross-checks against the YAML. See .claude/RL-DESIGN.md for the reasoning
/// behind each value.
///
/// SPLIT INTO "DYNAMICS" AND "SHAPING". Values that change the GAME the policy plays (clock, decision
/// period, match length, zone rules) are hashed into <c>rules_hash</c> and block a resume when changed
/// (RL-DESIGN §9). Reward-shaping weights are NOT: potential-based shaping provably leaves the optimal
/// policy unchanged (§7.3), so retuning them is a legitimate mid-run change. They are logged instead.
/// </summary>
[CreateAssetMenu(menuName = "RL/Training Settings", fileName = "RLTrainingSettings")]
public class RLTrainingSettings : ScriptableObject
{
    [Header("Level")]
    [Tooltip("Scene the training bootstrap loads. Must be in the build's scene list.")]
    public string levelScene = "[main] - better level";
    [Tooltip("Stable id of that level for telemetry (never the scene path — paths get renamed).")]
    public string mapId = "main_better_level";
    [Tooltip("Gameplay hex size the observation/action layout was designed for. The runner refuses to " +
             "start if the level's HexGrid disagrees — the action space is measured in hexes.")]
    public int expectedHexSize = 12;

    [Header("Simulation clock  [dynamics — hashed]")]
    [Tooltip("Fixed simulation steps per second. Every frame advances exactly 1/this seconds " +
             "(Time.captureDeltaTime), however fast the machine runs. MUST equal engine_settings." +
             "capture_frame_rate in the trainer YAML; the launcher checks.")]
    public int ticksPerSecond = 30;
    [Tooltip("Seconds of game time between commander decisions (RL-DESIGN §12: 1–2 Hz assumed).")]
    public float decisionPeriodSeconds = 1f;

    [Header("Fog of war  [dynamics — hashed]")]
    [Tooltip("Commanders see only what their side has SPOTTED (VisibilitySystem): enemy armies, enemy occupancy " +
             "and enemy presence in zones are the spotted units only, plus a short memory of armies seen recently. " +
             "Off = all-seeing (e.g. a no-fog warm-up stage). The critic/reward is always fully informed.")]
    public bool fogOfWar = true;
    [Tooltip("Seconds a commander keeps remembering an enemy army after losing sight of it (its last-seen " +
             "position, size and age are observed). Forgotten sooner if the spot it was seen at is in view again " +
             "and it is not there.")]
    [Min(0f)] public float enemyMemorySeconds = 30f;

    [Header("Match  [dynamics — hashed]")]
    [Tooltip("Match length when the curriculum does not set match_seconds. 600 since 11.10 (the race runs to 200 " +
             "points and contested zones pay nobody, so matches last about twice as long).")]
    public int defaultMatchSeconds = 600;
    [Tooltip("Coins each side spends on its opening army when the curriculum does not set army_budget. " +
             "-1 = the roster's starting money (what a human gets in the shop).")]
    public int defaultArmyBudget = -1;
    [Tooltip("Probability per match that the sides swap deployment areas (RL-DESIGN §8.3).")]
    [Range(0f, 1f)] public float swapSidesProbability = 0.5f;
    [Tooltip("Hard safety cap: a match still running this many seconds past its clock is force-judged.")]
    public int overtimeSafetySeconds = 30;

    [Header("Zones  [dynamics — hashed]")]
    public ZoneRandomizationSettings zones = new ZoneRandomizationSettings();

    [Header("Reward shaping  [NOT hashed — potential-based, see class summary]")]
    [Tooltip("Discount factor. MUST equal reward_signals.extrinsic.gamma in the trainer YAML — the " +
             "shaping term gamma·Phi(s') − Phi(s) is only policy-invariant with the trainer's own gamma.")]
    public float gamma = 0.999f;
    [Tooltip("Weight of the zone term Z(s). Keep > wArmy (RL-DESIGN §7.6: army value alone breeds cowardice).")]
    public float wZones = 0.45f;
    [Tooltip("Z(s) counts the zones PAYING each side (held, no enemy inside — VictoryPoints) instead of the zones it " +
             "owns. Decision 11.10: stepping onto an enemy flag stops its points, so contesting it raises Φ at once and " +
             "retaking a flag is worth twice a neutral one; an intruder on your flag lowers it. Still a state, so it " +
             "cannot be farmed (§7.3). Off = count owned zones (the rule before 11.10).")]
    public bool zoneTermCountsPayingZones = true;
    [Tooltip("Weight of the army-value term A(s).")]
    public float wArmy = 0.1f;
    [Tooltip("Weight of the income term E(s).")]
    public float wEconomy = 0.03f;
    [Tooltip("Weight of the victory-points term P(s) = (points_mine − points_enemy) / target — the lead in the race " +
             "that wins the battle. Rewards banking points and makes recapturing zones from a leader worth it.")]
    public float wPoints = 0.22f;
    [Tooltip("Weight of partial capture progress inside Z(s) — removes the dead zone while a bar fills. Raised " +
             "0.15 → 0.4 on 11.10: in losses the policy left captures half-finished (evaluation of commander_018).")]
    public float kappa = 0.4f;
    [Tooltip("Weight of the projected-race term R(s) (decision 14.10): the points margin, as a share of the target, at the " +
             "moment the race would end if every zone kept paying as it pays now (first side to the target, or the clock). " +
             "It folds 'how much each side has' and 'how fast each side scores' into one prediction, so taking a second " +
             "zone or switching off an enemy flag moves Φ at once, on any layout. With no zone paying it equals P(s). A " +
             "state, so it keeps every §7.3 guarantee. Use it INSTEAD of wPoints (set wPoints to 0) so Σ|w| stays < 1.")]
    public float wRace = 0f;
    [Tooltip("Terminal reward for a match the TIME-LIMIT TIEBREAK decided on ARMY VALUE or DAMAGE DEALT (the non-territorial " +
             "rungs), as a fraction of a real win (all zones / enemy army destroyed = ±1). More zones or more capture " +
             "progress at the clock still pay ±1. Decision 28.09: 0.2. At ±1 " +
             "training paid a full win for out-lasting the clock with the bigger army, so under fog the policy learned " +
             "to never move (commander_006: 46% → 94% HOLD in 30 min; most self-play games timed out). The in-game " +
             "tiebreak rule is unchanged — this only scales what the RL reward pays for it. 1 = the old behaviour.")]
    [Range(0f, 1f)] public float timeoutTiebreakReward = 0.2f;

    [Header("Opening matches  [training distribution — NOT hashed]")]
    [Tooltip("SELF-PLAY ONLY: fraction of matches cut to openingMatchSeconds (decision 14.10). The clock then decides on " +
             "points (±1, the normal time-limit rule), so the result is about the opening — the race for the zones that " +
             "decided the plateaued evaluations. The observation shows the time left, so the policy knows the match is " +
             "short. Eval, record, duel and canary always play the full game. 0 = off.")]
    [Range(0f, 1f)] public float openingMatchFraction = 0f;
    [Tooltip("Length of an opening match, seconds. Only applied when shorter than the match the curriculum asks for.")]
    [Min(10)] public int openingMatchSeconds = 90;

    [Header("Agent")]
    [Tooltip("ML-Agents behaviour name. MUST match the behaviour key in the trainer YAML.")]
    public string behaviorName = "Commander";

    [Header("Scripted commander (teacher / fixed opponent)")]
    [Tooltip("Engagement range the Utility AI scoring uses, metres.")]
    public float scriptedEngagementRange = 55f;
    [Tooltip("SELF-PLAY ONLY: fraction of matches in which one side (chosen at random) is the scripted commander " +
             "instead of the policy. Pure self-play never shows the policy a threat its own copies do not produce — " +
             "measured 27.09: under fog both copies stopped fighting AND never contested zones (60% draws), so the " +
             "scripted zone rush won every evaluation in ~57 s. 0 = pure self-play. Training-distribution setting: " +
             "not part of the game fingerprint.")]
    [Range(0f, 1f)] public float scriptedOpponentFraction = 0.35f;
    [Tooltip("How often each scripted STYLE plays a scripted side, indexed by ScriptedStyle (Rush, BaitAndFlank, Raider; " +
             "a missing entry counts as 0, so a shorter array leaves the newer styles out): " +
             "relative weights, rolled per side per match in self-play (the scripted opponent), record (the demos " +
             "behaviour cloning copies), watch and duel. Eval and canary always use Rush unless a style is forced on " +
             "the command line, so the absolute skill curve and the drift check keep the same opponent. Training-" +
             "distribution setting: not part of the game fingerprint.")]
    public float[] scriptedStyleWeights = { 1f, 1f };
    [Tooltip("The scripted commander leaves ONE army (its smallest inside) on every zone it holds while it has more " +
             "than one army. Decision 11.10: a zone with an enemy inside pays nobody, so a holder that walks off its " +
             "flags hands the points away. Off = the pre-11.10 rush (every army leaves a secure flag). Hashed: it " +
             "changes the fixed evaluation opponent.")]
    public bool scriptedGarrisonHeldZones = true;
    [Tooltip("The scripted commander's reinforcements: it saves up for the roster card whose unit type its side fields the " +
             "FEWEST armies of (ties → roster order) and buys nothing until that card is affordable. Decision 17.10: buying " +
             "the first AFFORDABLE card meant artillery (5 coins) almost every time — 186 of 186 purchases in a 12-match duel " +
             "on the archers level — so the scripted side never reinforced with archers, infantry or cavalry. Off = the old " +
             "first-affordable cycle. Hashed: it changes the fixed evaluation opponent and the demonstrations.")]
    public bool scriptedBalancedPurchases = true;
    [Tooltip("Only ONE army per side may buy (its lowest-id army, RLTickContext.IsBuyer): the purchase branch is masked to " +
             "'nothing' for every other army. Decision 18.10: with a buy option on every army the policy could not save up — " +
             "every army had to pick 'nothing' every second until a dearer card was affordable — and bought artillery for ~98% " +
             "of reinforcements. The scripted commander has always bought this way. Off = every army may buy. Hashed: it " +
             "changes what the policy can do.")]
    public bool singleBuyerPerSide = true;

    [Header("Telemetry")]
    [Tooltip("Fraction of SELF-PLAY matches whose full observation/action trajectories are written " +
             "(the trainer already has them; this is the offline/Stage-2 corpus). Record and eval " +
             "modes write every match; canary and watch write none.")]
    [Range(0f, 1f)] public float trajectorySampleRate = 0.1f;
    [Tooltip("Seconds between match_snapshot events.")]
    public int snapshotEverySeconds = 5;
    [Tooltip("Seconds between economy_tick events.")]
    public int economyEverySeconds = 10;

    [Header("Editor play")]
    [Tooltip("Mode used when you press Play on the RLTraining scene with no command line.")]
    public RLMode editorMode = RLMode.Watch;
    [Tooltip("Keep the editor at real-time speed in Watch mode so you can follow the match.")]
    public bool editorWatchRealtime = true;

    [Header("Play mode (editor playground — a human vs. the trained model)")]
    [Tooltip("Which side you control. The other side is the trained model (playModel), run in inference.")]
    public TeamType playHumanTeam = TeamType.Blue;
    [Tooltip("The trained model the non-human side plays with. Tools ▸ RL ▸ Update Play Model From " +
             "Latest Checkpoint refreshes this from the current run's newest checkpoint.")]
    public Unity.InferenceEngine.ModelAsset playModel;

    public int DecisionFrames => Mathf.Max(1, Mathf.RoundToInt(decisionPeriodSeconds * ticksPerSecond));
}

/// <summary>How the zone randomiser may place pressure zones (RL-DESIGN §8.3 + the "sensible placement" rules).</summary>
[Serializable]
public class ZoneRandomizationSettings
{
    [Tooltip("Zone counts to pick from, uniformly per match (repeat a value to weight it). Keep them ODD " +
             "(RL-DESIGN §7.5a: an odd count cannot split evenly). The curriculum's zone_count overrides.")]
    public int[] zoneCountChoices = { 1, 3, 3, 3, 5 };

    [Tooltip("Capture-circle radius range, metres. Varied per zone per match. The prefab's 25 m is the " +
             "authored reference, not a limit.")]
    public float minRadius = 18f;
    public float maxRadius = 38f;

    [Tooltip("Minimum clear ground between two zone circles (edge to edge), metres — no overlapping zones.")]
    public float minGapBetweenZones = 25f;
    [Tooltip("Minimum distance from a zone's edge to either deployment area's centre, metres — no zone " +
             "that is captured just by spawning.")]
    public float minDistanceFromBase = 70f;
    [Tooltip("Minimum distance from a zone's edge to the play-area border, metres.")]
    public float edgeMargin = 10f;

    [Tooltip("Share of sample points inside the circle that must be on the NavMesh (reachable, dry, not " +
             "a cliff). 0.8 lets a zone touch a riverbank but never sit in the sea.")]
    [Range(0.5f, 1f)] public float walkableCoverage = 0.8f;
    [Tooltip("Sample points used for that coverage test (centre + three rings). 49 keeps the estimate " +
             "within a few percent of a dense grid check (measured: 25 samples let a 69 %-walkable zone through).")]
    public int coverageSamples = 49;

    [Tooltip("Largest allowed imbalance between the two bases' total path lengths to all zones, as a " +
             "fraction: |Σred − Σblue| / (Σred + Σblue). 0.25 keeps layouts roughly fair.")]
    [Range(0.05f, 1f)] public float fairnessTolerance = 0.3f;

    [Tooltip("Placement attempts per layout before falling back to the authored layout.")]
    public int maxAttempts = 300;

    [Tooltip("Probability of playing the level's AUTHORED zone layout instead of a random one. 0 in " +
             "training keeps the authored layout a HELD-OUT test (RL-DESIGN §8.5); eval mode uses it.")]
    [Range(0f, 1f)] public float authoredLayoutProbability = 0f;
}

/// <summary>What the training scene is doing this run. Chosen by --rl-mode (builds) or the settings (editor).</summary>
public enum RLMode
{
    /// <summary>Both sides are the policy under training (the trainer is connected). The default in builds.</summary>
    SelfPlay,
    /// <summary>Red = the policy (trainer in --inference), Blue = the scripted commander. Authored layout by default.</summary>
    Eval,
    /// <summary>Both sides scripted, recording ML-Agents .demo files for behaviour cloning. Quits after N matches.</summary>
    Record,
    /// <summary>Both sides scripted on fixed seeds; writes canary.json and quits (RL-DESIGN §9.7).</summary>
    Canary,
    /// <summary>Both sides scripted, looping forever — for watching and debugging in the editor.</summary>
    Watch,
    /// <summary>One side is a human via normal input (playHumanTeam); the other runs playModel in
    /// inference. Editor-only playground — press Play on the RLTraining scene to try the latest checkpoint.</summary>
    Play,
    /// <summary>Both sides scripted, each with its own STYLE (--rl-red-style / --rl-blue-style): validates a new
    /// teacher against the existing one. Writes match logs only (no demos, no trajectories). Quits after N matches.</summary>
    Duel
}

/// <summary>
/// The scripted commander's playing styles (APPEND ONLY — the index is used by scriptedStyleWeights and logs).
///   Rush         the original teacher: every army to the nearest zone not securely held, spread over zones.
///   BaitAndFlank one army takes the zone as bait; the others wait beside it, in cover where there is cover, and
///                strike whatever engages the bait (<see cref="BaitAndFlankTeacher"/>).
///   Raider       the rush, plus one fast army that raids the enemy's held zones: it stands in one so it stops paying,
///                captures it if unopposed, and backs off from a stronger enemy (<see cref="RaiderTeacher"/>).
/// </summary>
public enum ScriptedStyle
{
    Rush = 0,
    BaitAndFlank = 1,
    Raider = 2
}
