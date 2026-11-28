using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Demonstrations;
using Unity.MLAgents.Policies;
using Unity.MLAgents.Sensors;
using UnityEngine;

/// <summary>
/// MatchRunner — plays match after match in the training arena, without ever reloading the scene
/// (RL-DESIGN §11 step 2). It owns the episode: resetting the battle, randomising the map, spawning
/// armies, giving each army a commander agent, stepping ML-Agents on a fixed decision tick, paying the
/// reward, ending the episode, and writing the telemetry.
///
/// ONE MATCH = ONE EPISODE. A match ends when <see cref="BattleOutcome"/> decides it (all zones held,
/// an army wiped out, or the clock ran out and the tiebreak cascade judged it). The runner never
/// decides a winner itself; it only force-judges with the SAME cascade if a match overruns its clock
/// by <see cref="RLTrainingSettings.overtimeSafetySeconds"/> (logged as overtime_forced).
///
/// THE TICK. Every frame is exactly 1/ticksPerSecond of game time (<see cref="TrainingProfile"/>). Every
/// <see cref="RLTrainingSettings.DecisionFrames"/> frames the runner: snapshots the battle once
/// (<see cref="RLTickContext"/>), pays the shaping reward for the transition since the last tick, asks
/// every agent for a decision and steps the Academy — observation → action within one frame, never
/// dependent on wall-clock time.
///
/// REWARD TIMING. The shaping reward γΦ(s_k) − Φ(s_{k−1}) is added BEFORE the Academy step at tick k,
/// so ML-Agents delivers it together with observation s_k — i.e. credited to the action taken at k−1,
/// which caused it. Adding it after the step would credit every reward one decision late.
///
/// TEAMS. One MA-POCA group per side (RL-DESIGN §3.4); both sides use the same behaviour name with
/// TeamId 0/1, which is what ML-Agents self-play keys on. Scripted sides (eval opponent, record,
/// canary, watch) run the same agents in HeuristicOnly mode, so every mode exercises the same code.
///
/// RESET WITHOUT RELOAD. Statics and singletons that assume "one match per play session" are reset
/// explicitly (BattleOutcome, MatchTimer, BattleEconomy, BattleStats, zones, spawner, morale); units are
/// destroyed a frame before the next match starts so their OnDestroy bookkeeping has run.
/// </summary>
[DefaultExecutionOrder(-50)]
public class MatchRunner : MonoBehaviour
{
    public RLTrainingSettings Settings { get; private set; }
    public RLRuntimeConfig Config { get; private set; }
    public HexGrid Grid { get; private set; }
    public MapAnalysis Map { get; private set; }
    public RLTickContext Context { get; } = new RLTickContext();
    public bool Headless { get; private set; }

    private enum Phase { Idle, Clearing, Running, Finished }
    private Phase _phase = Phase.Idle;

    private BattleOutcome _outcome;
    private MatchTimer _timer;
    private BattleEconomy _economy;
    private MatchArmySpawner _spawner;
    private MoraleManager _morale;
    private ZoneRandomizer _zones;
    private CommanderRewardShaper _shaper;
    private MatchLogger _log;
    private TrajectoryWriter _traj;
    private readonly SimpleMultiAgentGroup[] _groups = { new SimpleMultiAgentGroup(), new SimpleMultiAgentGroup() };
    private readonly List<CommanderAgent> _agents = new List<CommanderAgent>(32);
    private readonly List<UnitController> _pendingStrip = new List<UnitController>(64);
    private int _stripAtFrame;

    // ---- match state
    private int _matchIndex;
    private int _seed;
    private System.Random _rng;
    private int _frame;
    private int _matchSeconds, _budget;
    private bool _swapped, _trajThisMatch, _decided, _overtimeForced, _opening;
    private BattleResult _result;
    private ZoneRandomizer.Layout _layout;
    private LoadoutGenerator.Loadout[] _loadouts;
    private string _mapHash;
    private readonly Dictionary<CaptureZone, int> _lastOwner = new Dictionary<CaptureZone, int>();
    private readonly Dictionary<int, bool> _lastInCombat = new Dictionary<int, bool>();
    private readonly float[] _lastDamage = new float[2];
    private readonly int[] _deaths = new int[2];
    private int _zoneFlips;
    private int _matchesCompleted;
    private readonly TacticsTracker _tactics = new TacticsTracker();   // bushes / flanks / pincers → match_end

    // ---- canary accumulation
    private readonly List<string> _canaryRows = new List<string>();

    // ================================================================== setup

    public void Initialize(RLTrainingSettings settings, RLRuntimeConfig config, bool headless)
    {
        Settings = settings;
        Config = config;
        Headless = headless;

        Grid = HexGrid.Instance;
        _outcome = FindAnyObjectByType<BattleOutcome>();
        _timer = MatchTimer.Instance != null ? MatchTimer.Instance : FindAnyObjectByType<MatchTimer>();
        _economy = BattleEconomy.Instance;
        _spawner = FindAnyObjectByType<MatchArmySpawner>();
        _morale = MoraleManager.Instance;

        if (!Validate()) { _phase = Phase.Finished; return; }

        Map = new MapAnalysis(Grid, DeploymentZones.Instance, settings.fogOfWar);
        _zones = new ZoneRandomizer(Map, settings.zones);
        _shaper = new CommanderRewardShaper(settings);
        _mapHash = RLFingerprint.Sha256(settings.mapId + "\n" + Map.Describe() + "\n" + _zones.DescribeAuthored());

        Directory.CreateDirectory(config.LogRoot);
        _log = new MatchLogger(config.LogRoot);
        _traj = new TrajectoryWriter(config.LogRoot);

        // Manual stepping: the Academy steps exactly once per decision tick, from DecisionTick().
        Academy.Instance.AutomaticSteppingEnabled = false;

        MatchArmySpawner.ArmySpawned += OnArmySpawned;
        BattleOutcome.Decided += OnDecided;
        BattleStats.UnitDied += OnUnitDied;
        CaptureZoneRegistry.Changed += OnZonesChanged;
        ArmyThreatMonitor.ArmyShocked += OnArmyShocked;

        Debug.Log($"[MatchRunner] mode={RLRuntimeConfig.ModeKey(config.Mode)} seed={config.BaseSeed} " +
                  $"matches={(config.MatchLimit > 0 ? config.MatchLimit.ToString() : "∞")} log={config.LogRoot} " +
                  $"sim={RLFingerprint.Short(RLFingerprint.SimHash)} rules={RLFingerprint.Short(RLFingerprint.RulesHash)} " +
                  $"obs={RLFingerprint.Short(RLFingerprint.ObsHash)} map={RLFingerprint.Short(_mapHash)} " +
                  $"reachable hexes={Map.ReachableTiles.Count} trainer={(Academy.Instance.IsCommunicatorOn ? "connected" : "none")}");

        // Showcase: an RLDecisionOverlay in the scene can ask Watch mode to run the trained model on both sides.
        if (config.Mode == RLMode.Watch && settings.playModel != null)
        {
            RLDecisionOverlay overlay = FindAnyObjectByType<RLDecisionOverlay>();
            if (overlay != null && overlay.WatchWithTrainedModel) config.WatchWithModel = true;
            if (overlay != null && overlay.ZoneCount > 0) config.ZoneCountOverride = overlay.ZoneCount;
        }

        if (config.Mode == RLMode.SelfPlay && !Academy.Instance.IsCommunicatorOn)
            Debug.LogWarning("[MatchRunner] Self-play mode but no trainer is connected — agents will run their heuristic.");

        if (config.Mode == RLMode.Play)
        {
            if (Settings.playModel == null)
                Debug.LogWarning("[MatchRunner] Play mode with no playModel assigned — the other side will act on random weights. " +
                                 "Tools ▸ RL ▸ Update Play Model From Latest Checkpoint.");
            SelectionManager.RestrictSelectionToTeam = config.PlayHumanTeam;
            _humanTeam = config.PlayHumanTeam;
            PlayerViewManager views = PlayerViewManager.Instance;
            if (views != null)
            {
                views.SetActiveTeam(config.PlayHumanTeam);
                // Tab (PlayerViewManager) hands the human the OTHER side too, like the main scene does.
                views.ActivePlayerChanged += OnHumanViewChanged;
            }
        }

        _phase = Phase.Clearing;
    }

    bool Validate()
    {
        string missing = null;
        if (Grid == null) missing = "HexGrid";
        else if (_outcome == null) missing = "BattleOutcome";
        else if (_timer == null) missing = "MatchTimer";
        else if (_economy == null) missing = "BattleEconomy";
        else if (_spawner == null) missing = "MatchArmySpawner";
        else if (DeploymentZones.Instance == null) missing = "DeploymentZones";
        else if (CommandBus.Instance == null) missing = "CommandBus";
        if (missing != null)
        {
            Debug.LogError($"[MatchRunner] The level has no {missing}; cannot train in it.");
            return false;
        }
        if (Grid.GameplayHexSize != Settings.expectedHexSize)
        {
            Debug.LogError($"[MatchRunner] Level hex size is {Grid.GameplayHexSize} but the commander's action space was designed " +
                           $"for {Settings.expectedHexSize}. Change RLTrainingSettings.expectedHexSize deliberately (it changes rules_hash).");
            return false;
        }
        if (_economy.Roster != null && _economy.Roster.cards.Count > CommanderObsLayout.MaxCards)
            Debug.LogWarning($"[MatchRunner] Roster has {_economy.Roster.cards.Count} cards; the purchase action covers the first {CommanderObsLayout.MaxCards}.");
        return true;
    }

    void OnDestroy()
    {
        MatchArmySpawner.ArmySpawned -= OnArmySpawned;
        BattleOutcome.Decided -= OnDecided;
        BattleStats.UnitDied -= OnUnitDied;
        CaptureZoneRegistry.Changed -= OnZonesChanged;
        ArmyThreatMonitor.ArmyShocked -= OnArmyShocked;
        if (_phase == Phase.Running) _log?.EndMatch(aborted: true);
        _log?.Dispose();
        _traj?.Dispose();
        if (Config != null && Config.Mode == RLMode.Play)
        {
            SelectionManager.RestrictSelectionToTeam = null;
            if (PlayerViewManager.Instance != null) PlayerViewManager.Instance.ActivePlayerChanged -= OnHumanViewChanged;
        }
    }

    // ================================================================== play mode: human takes a side

    /// <summary>The side the human is commanding right now (Play mode). Starts as playHumanTeam; Tab swaps it.</summary>
    private TeamType? _humanTeam;

    /// <summary>
    /// Play mode, the human pressed Tab: they now command the side they are looking at. Selection follows
    /// the view, whatever was selected on the other side is dropped, and that side's agents stand down
    /// (see <see cref="IsHumanControlled"/>) so the model does not fight the human for the same army.
    /// Swapping back returns the side to its model.
    /// </summary>
    void OnHumanViewChanged(Camera cam)
    {
        PlayerViewManager views = PlayerViewManager.Instance;
        if (views == null) return;
        _humanTeam = views.ActiveTeam;
        SelectionManager.RestrictSelectionToTeam = _humanTeam;
        var all = UnitRegistry.All;
        for (int i = 0; i < all.Count; i++)
            if (all[i] != null && all[i].IsSelected && all[i].TeamType != _humanTeam.Value) all[i].IsSelected = false;
    }

    bool IsHumanControlled(TeamType team) => Config.Mode == RLMode.Play && _humanTeam.HasValue && _humanTeam.Value == team;

    void OnApplicationQuit()
    {
        if (_phase == Phase.Running) EndMatch(aborted: true);
    }

    // ================================================================== loop

    void Update()
    {
        switch (_phase)
        {
            case Phase.Clearing:
                BeginMatch();
                break;

            case Phase.Running:
                TrainingProfile.EnforceClock();
                _frame++;
                StripPendingUnits();

                if (_frame % Settings.DecisionFrames == 0) DecisionTick();
                if (_frame % Mathf.Max(1, Settings.ticksPerSecond) == 0) PerSecond();

                if (!_decided && _frame > (_matchSeconds + Settings.overtimeSafetySeconds) * Settings.ticksPerSecond)
                {
                    _overtimeForced = true;
                    _outcome.ForceDecide(BattleOutcome.JudgeTimeExpired());
                }
                if (_decided) EndMatch(aborted: false);
                break;
        }
    }

    // ================================================================== match start

    void BeginMatch()
    {
        _matchIndex++;
        _seed = Config.BaseSeed + _matchIndex;
        _rng = new System.Random(_seed);
        _frame = 0;
        _decided = _overtimeForced = false;
        _zoneFlips = 0;
        _deaths[0] = _deaths[1] = 0;
        _tactics.Reset();
        _lastDamage[0] = _lastDamage[1] = 0f;
        _lastInCombat.Clear();

        // ---- episode parameters: the curriculum in self-play, fixed defaults elsewhere (comparable)
        EnvironmentParameters ep = Academy.Instance.EnvironmentParameters;
        bool curriculum = Config.Mode == RLMode.SelfPlay;
        int defaultBudget = Settings.defaultArmyBudget >= 0 ? Settings.defaultArmyBudget
                          : (_economy.Roster != null ? _economy.Roster.startingMoney : 50);
        _matchSeconds = curriculum ? Mathf.RoundToInt(ep.GetWithDefault("match_seconds", Settings.defaultMatchSeconds)) : Settings.defaultMatchSeconds;
        _budget = curriculum ? Mathf.RoundToInt(ep.GetWithDefault("army_budget", defaultBudget)) : defaultBudget;
        int zoneCountParam = curriculum ? Mathf.RoundToInt(ep.GetWithDefault("zone_count", 0f)) : 0;
        // Fixed per-process overrides for the non-curriculum modes: demonstrations are recorded at each curriculum
        // STAGE (a fresh policy spends its first hours on short one-zone games and must imitate THOSE situations).
        if (!curriculum)
        {
            if (Config.MatchSecondsOverride > 0) _matchSeconds = Config.MatchSecondsOverride;
            if (Config.BudgetOverride > 0) _budget = Config.BudgetOverride;
            if (Config.ZoneCountOverride >= 0) zoneCountParam = Config.ZoneCountOverride;
        }
        // Opening matches (decision 14.10): some self-play matches are cut short so the clock judges the opening race.
        // Own RNG stream, so every other per-seed draw (sides, layout, loadouts, opponent mix) is unchanged.
        _opening = false;
        if (curriculum && Settings.openingMatchFraction > 0f && Settings.openingMatchSeconds < _matchSeconds &&
            new System.Random(_seed ^ 0x0BE41A6).NextDouble() < Settings.openingMatchFraction)
        {
            _matchSeconds = Settings.openingMatchSeconds;
            _opening = true;
        }

        // ---- reset the battle systems (no scene reload)
        BattleStats.ResetForNewMatch();
        _outcome.ResetForNewMatch();
        _timer.Restart(_matchSeconds);
        _spawner.ResetForNewMatch();
        if (_morale != null) _morale.ResetForNewMatch();

        // ---- map: sides, zones
        _swapped = _rng.NextDouble() < Settings.swapSidesProbability;
        DeploymentZones.Instance.SidesSwapped = _swapped;
        int[] choices = Settings.zones.zoneCountChoices;
        int zoneCount = zoneCountParam > 0 ? zoneCountParam
                      : (choices != null && choices.Length > 0 ? choices[_rng.Next(choices.Length)] : 3);
        bool authored = Config.ForceAuthoredLayout && !Config.ForceRandomLayout;
        _layout = _zones.Apply(_rng, zoneCount, authored);
        _lastOwner.Clear();
        foreach (CaptureZone z in CaptureZoneRegistry.All) _lastOwner[z] = -1;

        // ---- armies: buy both openings, hand the leftovers to the economy, deploy
        ArmyRoster roster = _economy.Roster;
        _loadouts = LoadoutGenerator.GeneratePair(roster, _budget, _rng);
        MatchLoadout.Begin(roster, _seed);
        MatchLoadout.SetSide(TeamType.Red, _loadouts[0].CardCounts, _loadouts[0].Leftover);
        MatchLoadout.SetSide(TeamType.Blue, _loadouts[1].CardCounts, _loadouts[1].Leftover);
        _economy.ResetForNewMatch();                 // reads the leftovers from the pending loadout

        // ---- opponent mix: some self-play matches put the scripted commander on one side, so the policy meets
        // threats its own copies never produce (the zone rush). Own RNG stream, so every other per-seed draw
        // (layout, loadouts, sides) is unchanged. Decided before any agent exists: the side's agents are
        // created HeuristicOnly, exactly like the evaluation opponent.
        Config.ScriptedSideThisMatch = null;
        if (Config.Mode == RLMode.SelfPlay && Settings.scriptedOpponentFraction > 0f)
        {
            var mix = new System.Random(_seed ^ 0x5C1F7ED);
            if (mix.NextDouble() < Settings.scriptedOpponentFraction)
                Config.ScriptedSideThisMatch = mix.NextDouble() < 0.5 ? TeamType.Red : TeamType.Blue;
        }
        RollScriptedStyles();

        string matchId = _log.BeginMatch();
        _trajThisMatch = Config.Mode switch
        {
            RLMode.SelfPlay => _rng.NextDouble() < Config.TrajectorySampleRate,
            RLMode.Canary => false,
            RLMode.Watch => false,
            RLMode.Duel => false,
            _ => true
        };
        if (_trajThisMatch) _traj.Begin(matchId, RLFingerprint.ObsHash, RLFingerprint.RulesHash);
        LogMatchStart();

        _spawner.SpawnLoadout();                     // → OnArmySpawned → one agent per army
        Context.ResetKnowledge();   // nobody remembers the previous match's armies
        _shaper.Begin();
        _phase = Phase.Running;
    }

    // ================================================================== agents

    void OnArmySpawned(AIArmy army)
    {
        if (_phase == Phase.Finished || army == null) return;
        // Play mode: the human's army gets no agent at all — SelectionManager/CommandBus drives it,
        // exactly like the production game (RL-DESIGN: what a policy sends IS what a client would send).
        if (!Config.IsHuman(army.Team)) CreateAgent(army);
        foreach (UnitController u in army.Units) _pendingStrip.Add(u);
        _stripAtFrame = _frame + 2;   // after the units' Start has added its view components

        if (_log.InMatch)
        {
            StringBuilder sb = _log.Begin(_frame, "army_spawned", army.Team);
            JsonText.KV(sb, "army", army.Id).Append(',');
            JsonText.KV(sb, "units", army.Units.Count).Append(',');
            JsonText.KV(sb, "unit_type", army.Units.Count > 0 && army.Units[0].unitType != null ? army.Units[0].unitType.name : "unknown").Append(',');
            JsonText.KV(sb, "reinforcement", _phase == Phase.Running);
            _log.Commit();
        }
    }

    void CreateAgent(AIArmy army)
    {
        TeamType team = army.Team;
        bool scripted = Config.IsScripted(team);

        var go = new GameObject($"Commander_{JsonText.TeamKey(team)}_{army.Id}");
        go.SetActive(false);
        go.transform.SetParent(transform, false);

        var bp = go.AddComponent<BehaviorParameters>();
        bp.BehaviorName = Settings.behaviorName;
        bp.TeamId = (int)team;
        bp.BrainParameters.VectorObservationSize = CommanderObsLayout.VectorSize;
        bp.BrainParameters.NumStackedVectorObservations = 1;
        bp.BrainParameters.ActionSpec = ActionSpec.MakeDiscrete(CommanderObsLayout.BranchSizes);
        bp.UseChildSensors = false;
        bp.BehaviorType = scripted ? BehaviorType.HeuristicOnly : BehaviorType.Default;
        // Play mode: no trainer is connected, so Default would fall back to random weights unless a
        // trained model is explicitly assigned for inference.
        if ((Config.Mode == RLMode.Play || Config.WatchWithModel) && !scripted) bp.Model = Settings.playModel;

        var armies = go.AddComponent<BufferSensorComponent>();
        armies.SensorName = CommanderObsLayout.ArmiesSensorName;
        armies.ObservableSize = CommanderObsLayout.ArmyFeatureSize;
        armies.MaxNumObservables = CommanderObsLayout.MaxArmies;
        var zones = go.AddComponent<BufferSensorComponent>();
        zones.SensorName = CommanderObsLayout.ZonesSensorName;
        zones.ObservableSize = CommanderObsLayout.ZoneFeatureSize;
        zones.MaxNumObservables = CommanderObsLayout.MaxZones;

        // The agent MUST be added before the recorder: DemonstrationRecorder [RequireComponent(typeof(Agent))]
        // would otherwise auto-add a bare base Agent, attach to it (recording nothing), and that empty agent
        // would join the Academy with zero observations. Measured: every demo was a 77-byte header.
        var agent = go.AddComponent<CommanderAgent>();
        agent.Bind(this, army, scripted);

        if (Config.RecordsDemonstrations)
        {
            var rec = go.AddComponent<DemonstrationRecorder>();
            // mlagents reads a demo FOLDER non-recursively, so parallel recorders share one folder; a
            // per-process prefix keeps their file names from colliding (ML-Agents caps names at 16 chars).
            rec.DemonstrationName = "p" + (System.Diagnostics.Process.GetCurrentProcess().Id % 100000);
            rec.DemonstrationDirectory = DemoDirectory;
            rec.Record = true;
        }

        go.SetActive(true);

        _groups[(int)team].RegisterAgent(agent);
        _agents.Add(agent);
    }

    public string DemoDirectory => Path.Combine(Config.LogRoot, "demos",
        RLFingerprint.Short(RLFingerprint.RulesHash) + "_" + RLFingerprint.Short(RLFingerprint.ObsHash));

    void StripPendingUnits()
    {
        if (_pendingStrip.Count == 0 || _frame < _stripAtFrame) return;
        for (int i = 0; i < _pendingStrip.Count; i++) TrainingProfile.StripUnit(_pendingStrip[i], Headless);
        _pendingStrip.Clear();
    }

    // ================================================================== decision tick

    void DecisionTick()
    {
        // FOG OF WAR: spotting is recomputed exactly when it is read — once per decision, both teams — instead
        // of on the system's own 0.5 s clock (TrainingProfile puts it in manual mode; human Play keeps the clock).
        VisibilitySystem vis = VisibilitySystem.Instance;
        if (Settings.fogOfWar && vis != null && vis.isActiveAndEnabled && vis.ManualTick) vis.TickAllTeams();
        Context.Configure(Settings.fogOfWar, Settings.enemyMemorySeconds);
        Context.Build(Grid, _frame, Settings.ticksPerSecond, _timer);

        // Armies that died since the last tick: their agents leave the group (POCA treats them as done).
        for (int i = _agents.Count - 1; i >= 0; i--)
        {
            CommanderAgent a = _agents[i];
            if (a != null && a.Army != null && a.Army.IsAlive) continue;
            if (a != null)
            {
                if (_log.InMatch)
                {
                    StringBuilder sb = _log.Begin(_frame, "army_destroyed", a.Team);
                    JsonText.KV(sb, "army", a.Army != null ? a.Army.Id : -1);
                    _log.Commit();
                }
                Destroy(a.gameObject);
            }
            _agents.RemoveAt(i);
        }

        // Teammates' orders in force go onto the snapshots BEFORE anyone observes (coordination channel).
        for (int i = 0; i < _agents.Count; i++) _agents[i].PublishOrder(Context);
        if (_phase == Phase.Running) _tactics.Tick(Context, Settings.DecisionFrames / (float)Settings.ticksPerSecond);

        LogEngagementChanges();

        // Reward for the transition INTO this state, delivered with this state's observation (see class summary).
        float r = _shaper.Tick();
        _groups[0].AddGroupReward(r);
        _groups[1].AddGroupReward(-r);
        if (_trajThisMatch) _traj.Reward(_frame, r);

        for (int i = 0; i < _agents.Count; i++)
        {
            if (IsHumanControlled(_agents[i].Team)) continue;   // Play mode: the human took this side over
            _agents[i].OnDecisionTick();
            _agents[i].RequestDecision();
        }
        Academy.Instance.EnvironmentStep();
    }

    /// <summary>Called by an agent with the action it just received (policy or heuristic).</summary>
    public void RecordDecision(CommanderAgent agent, int[] actions, float[] vec, float[] armies, int nArmies, float[] zones, int nZones)
    {
        if (_trajThisMatch)
            _traj.Decision(_frame, agent.Army != null ? agent.Army.Id : -1, agent.Team, agent.Scripted,
                           vec, armies, nArmies, zones, nZones, actions);

        if (!_log.InMatch) return;
        HexCoord off = CommanderObsLayout.Disc[Mathf.Clamp(actions[1], 0, CommanderObsLayout.DiscCells - 1)];
        StringBuilder sb = _log.Begin(_frame, "decision", agent.Team);
        JsonText.KV(sb, "army", agent.Army != null ? agent.Army.Id : -1).Append(',');
        JsonText.KV(sb, "action", CommanderObsLayout.ActionTypeKeys[Mathf.Clamp(actions[0], 0, CommanderObsLayout.ActionTypeCount - 1)]).Append(',');
        JsonText.Key(sb, "target").Append('[').Append(off.q).Append(',').Append(off.r).Append("],");
        JsonText.KV(sb, "formation", CommanderObsLayout.FormationKeys[Mathf.Clamp(actions[2], 0, CommanderObsLayout.FormationCount - 1)]).Append(',');
        JsonText.KV(sb, "purchase", actions[3] - 1).Append(',');
        JsonText.KV(sb, "scripted", agent.Scripted);
        _log.Commit();
    }

    // ================================================================== match end

    void OnDecided(BattleResult result)
    {
        if (_phase != Phase.Running) return;
        _result = result;
        _decided = true;
    }

    void EndMatch(bool aborted)
    {
        if (_phase != Phase.Running) return;

        // Terminal reward: outcome − Φ(s_last) (Φ(terminal) = 0); nothing for an aborted match.
        float r = _shaper.Terminal(_result, aborted);
        _groups[0].AddGroupReward(r);
        _groups[1].AddGroupReward(-r);
        if (aborted)
        {
            _groups[0].GroupEpisodeInterrupted();
            _groups[1].GroupEpisodeInterrupted();
        }
        else
        {
            _groups[0].EndGroupEpisode();
            _groups[1].EndGroupEpisode();
        }

        byte outcome = aborted ? (byte)3 : _result.IsDraw ? (byte)2 : (byte)(int)_result.Winner;
        if (_trajThisMatch) _traj.End(_frame, outcome, r);
        LogMatchEnd(aborted);
        _log.EndMatch(aborted);
        ReportStats(aborted);
        if (Config.Mode == RLMode.Canary && !aborted) AddCanaryRow();

        // Agents go now (their episode is already ended, so no extra "done" is sent); units next frame.
        foreach (CommanderAgent a in _agents) if (a != null) Destroy(a.gameObject);
        _agents.Clear();
        ClearBattlefield();

        if (!aborted) _matchesCompleted++;
        if (Config.MatchLimit > 0 && _matchesCompleted >= Config.MatchLimit)
        {
            Finish();
            return;
        }
        _phase = Phase.Clearing;
    }

    void ClearBattlefield()
    {
        var units = new List<UnitController>(UnitRegistry.All);
        foreach (UnitController u in units) if (u != null) Destroy(u.gameObject);
        ArmyRegistry.Clear();
        _pendingStrip.Clear();
    }

    void Finish()
    {
        _phase = Phase.Finished;
        if (Config.Mode == RLMode.Canary) WriteCanary();
        Debug.Log($"[MatchRunner] {_matchesCompleted} matches complete — quitting.");
        _log.Dispose();
        _traj.Dispose();
        _log = null;
        _traj = null;
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit(0);
#endif
    }

    // ================================================================== telemetry

    void LogMatchStart()
    {
        StringBuilder sb = _log.Begin(0, "match_start", null);
        JsonText.KV(sb, "mode", RLRuntimeConfig.ModeKey(Config.Mode)).Append(',');
        JsonText.KV(sb, "run_id", Config.RunId).Append(',');
        JsonText.KV(sb, "match_index", _matchIndex).Append(',');
        JsonText.KV(sb, "seed", _seed).Append(',');
        JsonText.KV(sb, "sim_hash", RLFingerprint.SimHash).Append(',');
        JsonText.KV(sb, "rules_hash", RLFingerprint.RulesHash).Append(',');
        JsonText.KV(sb, "obs_hash", RLFingerprint.ObsHash).Append(',');
        JsonText.KV(sb, "obs_shape", RLFingerprint.ObsShape).Append(',');
        JsonText.KV(sb, "map_hash", _mapHash).Append(',');
        JsonText.KV(sb, "map_id", Settings.mapId).Append(',');
        JsonText.KV(sb, "unity", Application.unityVersion).Append(',');
        JsonText.KV(sb, "ticks_per_second", Settings.ticksPerSecond).Append(',');
        JsonText.KV(sb, "decision_frames", Settings.DecisionFrames).Append(',');
        JsonText.KV(sb, "match_seconds", _matchSeconds).Append(',');
        JsonText.KV(sb, "opening", _opening).Append(',');
        JsonText.KV(sb, "army_budget", _budget).Append(',');
        JsonText.KV(sb, "sides_swapped", _swapped).Append(',');
        JsonText.KV(sb, "trajectory", _trajThisMatch).Append(',');

        JsonText.Key(sb, "controllers").Append('{');
        JsonText.KV(sb, "red", ControllerKey(TeamType.Red)).Append(',');
        JsonText.KV(sb, "blue", ControllerKey(TeamType.Blue)).Append("},");

        JsonText.Key(sb, "reward").Append('{');
        JsonText.KV(sb, "gamma", Settings.gamma).Append(',');
        JsonText.KV(sb, "w_zones", Settings.wZones).Append(',');
        JsonText.KV(sb, "w_army", Settings.wArmy).Append(',');
        JsonText.KV(sb, "w_economy", Settings.wEconomy).Append(',');
        JsonText.KV(sb, "kappa", Settings.kappa).Append(',');
        JsonText.KV(sb, "w_points", Settings.wPoints).Append(',');
        JsonText.KV(sb, "w_race", Settings.wRace).Append(',');
        JsonText.KV(sb, "opening_fraction", Settings.openingMatchFraction).Append(',');
        JsonText.KV(sb, "points_to_win", VictoryPoints.Target).Append(',');
        JsonText.KV(sb, "contested_zones_score", VictoryPoints.ContestedZonesScore).Append(',');
        JsonText.KV(sb, "zone_term_paying", Settings.zoneTermCountsPayingZones).Append(',');
        JsonText.KV(sb, "scripted_garrison", Settings.scriptedGarrisonHeldZones).Append(',');
        JsonText.KV(sb, "scripted_balanced_buy", Settings.scriptedBalancedPurchases).Append(',');
        JsonText.KV(sb, "single_buyer", Settings.singleBuyerPerSide).Append(',');
        JsonText.KV(sb, "timeout_tiebreak", Settings.timeoutTiebreakReward).Append("},");

        JsonText.Key(sb, "layout").Append('{');
        JsonText.KV(sb, "source", _layout.Source).Append(',');
        JsonText.KV(sb, "attempts", _layout.Attempts).Append(',');
        JsonText.KV(sb, "fairness", _layout.Fairness).Append(',');
        JsonText.Key(sb, "zones").Append('[');
        for (int i = 0; i < _layout.Zones.Count; i++)
        {
            if (i > 0) sb.Append(',');
            ZoneRandomizer.PlacedZone z = _layout.Zones[i];
            sb.Append('{');
            JsonText.KV(sb, "label", z.Label).Append(',');
            JsonText.Key(sb, "xz"); JsonText.XZ(sb, z.Position).Append(',');
            JsonText.KV(sb, "r", Mathf.Round(z.Radius * 10f) / 10f);
            sb.Append('}');
        }
        sb.Append("]},");

        ArmyRoster roster = _economy.Roster;
        JsonText.Key(sb, "loadouts").Append('{');
        JsonText.Key(sb, "red"); LoadoutGenerator.WriteJson(sb, roster, _loadouts[0]); sb.Append(',');
        JsonText.Key(sb, "blue"); LoadoutGenerator.WriteJson(sb, roster, _loadouts[1]); sb.Append("},");
        JsonText.Key(sb, "money").Append('{');
        JsonText.KV(sb, "red", _loadouts[0].Leftover).Append(',');
        JsonText.KV(sb, "blue", _loadouts[1].Leftover).Append('}');
        _log.Commit();
    }

    /// <summary>"policy", "scripted" (the original Rush style — unchanged so older queries keep working) or
    /// "scripted:&lt;style&gt;" for any other style.</summary>
    string ControllerKey(TeamType team)
    {
        if (!Config.IsScripted(team)) return "policy";
        ScriptedStyle st = Config.StyleOf(team);
        return st == ScriptedStyle.Rush ? "scripted" : "scripted:" + RLRuntimeConfig.StyleKeys[(int)st];
    }

    /// <summary>
    /// Each side's scripted STYLE for this match: forced on the command line, else Rush in eval / canary (the fixed
    /// opponent and the drift check must not change), else rolled from scriptedStyleWeights. Own RNG stream, so
    /// layout, loadouts and sides are the same draws as before styles existed.
    /// </summary>
    void RollScriptedStyles()
    {
        var rng = new System.Random(_seed ^ 0x57A1E5);
        bool fixedOpponent = Config.Mode == RLMode.Eval || Config.Mode == RLMode.Canary;
        for (int t = 0; t < 2; t++)
        {
            double roll = rng.NextDouble();
            if (Config.ForcedStyle[t].HasValue) Config.StyleThisMatch[t] = Config.ForcedStyle[t].Value;
            else if (fixedOpponent) Config.StyleThisMatch[t] = ScriptedStyle.Rush;
            else Config.StyleThisMatch[t] = PickStyle(Settings.scriptedStyleWeights, roll);
        }
    }

    static ScriptedStyle PickStyle(float[] weights, double roll)
    {
        int n = weights == null ? 0 : Mathf.Min(weights.Length, RLRuntimeConfig.StyleKeys.Length);   // ignore unknown styles
        float total = 0f;
        for (int i = 0; i < n; i++) total += Mathf.Max(0f, weights[i]);
        if (total <= 0f) return ScriptedStyle.Rush;
        float x = (float)roll * total;
        for (int i = 0; i < n; i++)
        {
            x -= Mathf.Max(0f, weights[i]);
            if (x < 0f) return (ScriptedStyle)i;
        }
        return (ScriptedStyle)(n - 1);
    }

    void LogMatchEnd(bool aborted)
    {
        StringBuilder sb = _log.Begin(_frame, "match_end", null);
        JsonText.Key(sb, "winner");
        if (aborted || _result.IsDraw) sb.Append("null"); else JsonText.Str(sb, JsonText.TeamKey(_result.Winner));
        sb.Append(',');
        JsonText.KV(sb, "reason", aborted ? "Aborted" : _result.Reason.ToString()).Append(',');
        JsonText.KV(sb, "tiebreak", _result.Tiebreak.ToString()).Append(',');
        JsonText.KV(sb, "is_draw", !aborted && _result.IsDraw).Append(',');
        JsonText.KV(sb, "aborted", aborted).Append(',');
        JsonText.KV(sb, "overtime_forced", _overtimeForced).Append(',');
        JsonText.KV(sb, "seconds", _frame / (float)Settings.ticksPerSecond).Append(',');
        WriteTeamPair(sb, "zones_held", BattleScore.ZonesHeld(TeamType.Red), BattleScore.ZonesHeld(TeamType.Blue)).Append(',');
        WriteTeamPair(sb, "victory_points", VictoryPoints.Of(TeamType.Red), VictoryPoints.Of(TeamType.Blue)).Append(',');
        WriteTeamPair(sb, "army_value", BattleScore.ArmyValue(TeamType.Red), BattleScore.ArmyValue(TeamType.Blue)).Append(',');
        WriteTeamPair(sb, "damage_dealt", BattleStats.DamageDealt(TeamType.Red), BattleStats.DamageDealt(TeamType.Blue)).Append(',');
        WriteTeamPair(sb, "deaths", _deaths[0], _deaths[1]).Append(',');
        JsonText.KV(sb, "zone_flips", _zoneFlips).Append(',');
        _tactics.WriteJson(sb); sb.Append(',');
        JsonText.KV(sb, "reward_red_total", _shaper.CumulativeRed);
        _log.Commit();
    }

    static StringBuilder WriteTeamPair(StringBuilder sb, string key, float red, float blue)
    {
        JsonText.Key(sb, key).Append('{');
        JsonText.KV(sb, "red", red).Append(',');
        JsonText.KV(sb, "blue", blue);
        return sb.Append('}');
    }

    void PerSecond()
    {
        if (!_log.InMatch) return;
        int second = _frame / Mathf.Max(1, Settings.ticksPerSecond);

        // damage_tick: damage each side DEALT in the last second, only when something happened.
        float dRed = BattleStats.DamageDealt(TeamType.Red) - _lastDamage[0];
        float dBlue = BattleStats.DamageDealt(TeamType.Blue) - _lastDamage[1];
        if (dRed > 0f || dBlue > 0f)
        {
            StringBuilder sb = _log.Begin(_frame, "damage_tick", null);
            JsonText.KV(sb, "red", dRed).Append(',');
            JsonText.KV(sb, "blue", dBlue);
            _log.Commit();
            _lastDamage[0] += dRed;
            _lastDamage[1] += dBlue;
        }

        if (Settings.economyEverySeconds > 0 && second % Settings.economyEverySeconds == 0)
        {
            StringBuilder sb = _log.Begin(_frame, "economy_tick", null);
            WriteTeamPair(sb, "money", BattleScore.Money(TeamType.Red), BattleScore.Money(TeamType.Blue)).Append(',');
            WriteTeamPair(sb, "income", BattleScore.Income(TeamType.Red), BattleScore.Income(TeamType.Blue));
            _log.Commit();
        }

        if (Settings.snapshotEverySeconds > 0 && second % Settings.snapshotEverySeconds == 0) LogSnapshot();

        // zone_progress for bars that are moving (a capture in progress), every second.
        foreach (CaptureZone z in CaptureZoneRegistry.All)
        {
            if (z == null || !z.HasProgress || z.Progress >= 1f) continue;
            StringBuilder sb = _log.Begin(_frame, "zone_progress", z.ProgressTeam);
            JsonText.KV(sb, "zone", z.Label).Append(',');
            JsonText.KV(sb, "progress", z.Progress).Append(',');
            JsonText.KV(sb, "contested", z.IsContested);
            _log.Commit();
        }
    }

    void LogSnapshot()
    {
        StringBuilder sb = _log.Begin(_frame, "snapshot", null);
        JsonText.Key(sb, "armies").Append('[');
        bool first = true;
        foreach (AIArmy a in ArmyRegistry.Armies)
        {
            if (!a.IsAlive) continue;
            if (!first) sb.Append(',');
            first = false;
            sb.Append('{');
            JsonText.KV(sb, "id", a.Id).Append(',');
            JsonText.KV(sb, "team", JsonText.TeamKey(a.Team)).Append(',');
            JsonText.KV(sb, "units", a.Units.Count).Append(',');
            JsonText.Key(sb, "xz"); JsonText.XZ(sb, a.Center).Append(',');
            JsonText.KV(sb, "combat", a.AnyInCombat);
            sb.Append('}');
        }
        sb.Append("],");
        JsonText.Key(sb, "zones").Append('[');
        IReadOnlyList<CaptureZone> zones = CaptureZoneRegistry.All;
        for (int i = 0; i < zones.Count; i++)
        {
            CaptureZone z = zones[i];
            if (i > 0) sb.Append(',');
            sb.Append('{');
            JsonText.KV(sb, "label", z.Label).Append(',');
            JsonText.Key(sb, "owner");
            if (z.HasOwner) JsonText.Str(sb, JsonText.TeamKey(z.Owner)); else sb.Append("null");
            sb.Append(',');
            JsonText.KV(sb, "progress", z.HasProgress ? z.Progress : 0f).Append(',');
            JsonText.KV(sb, "scoring", z.HasOwner && (VictoryPoints.ContestedZonesScore || z.IsScoring));
            sb.Append('}');
        }
        sb.Append("],");
        JsonText.KV(sb, "phi_red", _shaper.LastPhiRed);
        _log.Commit();
    }

    void OnZonesChanged()
    {
        if (_phase != Phase.Running || !_log.InMatch) return;
        foreach (CaptureZone z in CaptureZoneRegistry.All)
        {
            if (z == null) continue;
            int now = z.HasOwner ? (int)z.Owner : -1;
            if (!_lastOwner.TryGetValue(z, out int before)) before = -1;
            if (now == before) continue;
            _lastOwner[z] = now;
            _zoneFlips++;
            StringBuilder sb = _log.Begin(_frame, "zone_flip", z.HasOwner ? z.Owner : (TeamType?)null);
            JsonText.KV(sb, "zone", z.Label).Append(',');
            JsonText.Key(sb, "from");
            if (before < 0) sb.Append("null"); else JsonText.Str(sb, JsonText.TeamKey((TeamType)before));
            sb.Append(',');
            JsonText.Key(sb, "to");
            if (now < 0) sb.Append("null"); else JsonText.Str(sb, JsonText.TeamKey((TeamType)now));
            _log.Commit();
        }
    }

    void OnUnitDied(UnitController unit, TeamType team)
    {
        if (_phase != Phase.Running) return;
        _deaths[(int)team]++;
        if (!_log.InMatch) return;
        StringBuilder sb = _log.Begin(_frame, "unit_died", team);
        JsonText.KV(sb, "unit_type", unit.unitType != null ? unit.unitType.name : "unknown");
        _log.Commit();
    }

    void LogEngagementChanges()
    {
        if (!_log.InMatch) return;
        for (int i = 0; i < Context.Armies.Count; i++)
        {
            RLTickContext.ArmySnap s = Context.Armies[i];
            _lastInCombat.TryGetValue(s.Id, out bool was);
            if (was == s.InCombat) continue;
            _lastInCombat[s.Id] = s.InCombat;
            StringBuilder sb = _log.Begin(_frame, s.InCombat ? "engagement_start" : "engagement_end", s.Team);
            JsonText.KV(sb, "army", s.Id).Append(',');
            JsonText.Key(sb, "xz"); JsonText.XZ(sb, s.Center);
            _log.Commit();
        }
    }

    /// <summary>Called by an agent after it successfully submitted a purchase.</summary>
    /// <summary>A NEW attack order (not a repeat of the one in force) — counted for the tactics summary.</summary>
    public void OnAttackOrder(TeamType team, float concealed)
    {
        if (_phase == Phase.Running) _tactics.OnAttackOrder(team, concealed);
    }

    void OnArmyShocked(ArmyGroupManager.ArmyGroup group, ShockKind kind, int attackers)
    {
        if (_phase == Phase.Running && group != null) _tactics.OnArmyShocked(group.Team, kind, attackers);
    }

    public void OnPurchase(TeamType team, int card)
    {
        if (!_log.InMatch) return;
        ArmyCardDefinition def = _economy.Card(card);
        StringBuilder sb = _log.Begin(_frame, "purchase", team);
        JsonText.KV(sb, "card", def != null ? def.name : "card" + card).Append(',');
        JsonText.KV(sb, "cost", def != null ? def.cost : 0);
        _log.Commit();
    }

    void ReportStats(bool aborted)
    {
        if (aborted) return;
        StatsRecorder stats = Academy.Instance.StatsRecorder;
        stats.Add("Match/Length (s)", _frame / (float)Settings.ticksPerSecond);
        stats.Add("Match/Draw", _result.IsDraw ? 1f : 0f);
        // "Won on zones" keeps its name across the rule change: zones now win through the victory-points race.
        stats.Add("Match/Won on zones", _result.Reason == BattleWinReason.AllZonesHeld ||
                                        _result.Reason == BattleWinReason.PointsReached ? 1f : 0f);
        stats.Add("Match/Winner points", _result.IsDraw ? 0f : VictoryPoints.Of(_result.Winner));
        stats.Add("Match/Loser points", _result.IsDraw ? 0f : VictoryPoints.Of(BattleScore.Enemy(_result.Winner)));
        stats.Add("Match/Won on wipe-out", _result.Reason == BattleWinReason.ArmyDestroyed ? 1f : 0f);
        stats.Add("Match/Decided on time", _result.Reason == BattleWinReason.TimeExpired ? 1f : 0f);
        stats.Add("Match/Needed tiebreak", _result.Tiebreak != BattleTiebreak.None ? 1f : 0f);
        stats.Add("Match/Zone flips", _zoneFlips);
        stats.Add("Match/Opening match", _opening ? 1f : 0f);
        if (Config.Mode == RLMode.Eval)
            stats.Add("Eval/Policy win rate vs scripted", _result.IsDraw ? 0.5f : (_result.Winner == TeamType.Red ? 1f : 0f));
    }

    // ================================================================== canary (RL-DESIGN §9.7)

    void AddCanaryRow()
    {
        var sb = new StringBuilder(256);
        sb.Append('{');
        JsonText.KV(sb, "seed", _seed).Append(',');
        JsonText.KV(sb, "seconds", _frame / (float)Settings.ticksPerSecond).Append(',');
        JsonText.KV(sb, "winner", _result.IsDraw ? "draw" : JsonText.TeamKey(_result.Winner)).Append(',');
        JsonText.KV(sb, "reason", _result.Reason.ToString()).Append(',');
        JsonText.KV(sb, "deaths_red", _deaths[0]).Append(',');
        JsonText.KV(sb, "deaths_blue", _deaths[1]).Append(',');
        JsonText.KV(sb, "damage_red", BattleStats.DamageDealt(TeamType.Red)).Append(',');
        JsonText.KV(sb, "damage_blue", BattleStats.DamageDealt(TeamType.Blue)).Append(',');
        JsonText.KV(sb, "zone_flips", _zoneFlips);
        sb.Append('}');
        _canaryRows.Add(sb.ToString());
    }

    void WriteCanary()
    {
        string dir = Path.Combine(Config.LogRoot, "canary");
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder(4096);
        sb.Append('{');
        JsonText.KV(sb, "sim_hash", RLFingerprint.SimHash).Append(',');
        JsonText.KV(sb, "rules_hash", RLFingerprint.RulesHash).Append(',');
        JsonText.KV(sb, "map_hash", _mapHash).Append(',');
        JsonText.KV(sb, "base_seed", Config.BaseSeed).Append(',');
        JsonText.KV(sb, "match_seconds", Settings.defaultMatchSeconds).Append(',');
        JsonText.Key(sb, "matches").Append('[').Append(string.Join(",", _canaryRows)).Append("]}");
        string path = Path.Combine(dir, "canary.json");
        File.WriteAllText(path + ".tmp", sb.ToString());
        if (File.Exists(path)) File.Delete(path);
        File.Move(path + ".tmp", path);
        Debug.Log($"[MatchRunner] Canary written: {path}");
    }
}
