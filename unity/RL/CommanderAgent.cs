using System.Collections.Generic;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;

/// <summary>
/// CommanderAgent — the ML-Agents agent that commands ONE army (RL-DESIGN §3).
///
/// ONE AGENT PER ARMY, SHARED WEIGHTS. Every army on a side runs the same "Commander" behaviour; the
/// network is evaluated once per army with that army's own relative view of the battle. It is
/// therefore indifferent to how many armies exist, and armies can be bought and killed mid-match — an
/// army that dies simply has its agent destroyed, which ML-Agents reports to the team's MA-POCA group
/// as that agent being done (the group's critic keeps crediting it with the team's reward).
///
/// IT COMMANDS, IT DOES NOT CONTROL. Actions become the player's own orders on the
/// <see cref="CommandBus"/> — <see cref="MoveFormationCommand"/>, <see cref="AIAttackCommand"/>,
/// <see cref="PurchaseUnitCommand"/>. Formations, melee, pathing and every combat rule stay in
/// <see cref="UnitController"/>, so the policy inherits every combat fix instead of relearning it, and
/// what it sends is exactly what a multiplayer client would send.
///
/// COORDINATION WITHOUT A JOINT ACTION. Armies decide independently and simultaneously; what ties them
/// together is shared team sight (EnemyKnown) and, since 01.10, each teammate's ORDER IN FORCE in its army
/// entry (<see cref="PublishOrder"/> → <see cref="CommanderObsLayout.ArmyOrderSlot"/>), so one army can tell
/// that another is already heading for a zone and choose to flank or support instead.
///
/// ONE BUYER PER SIDE (18.10). Every army moves and fights on its own, but only the side's lowest-id army may buy
/// (<see cref="RLTickContext.IsBuyer"/>, switch <see cref="RLTrainingSettings.singleBuyerPerSide"/>): the purchase
/// branch is masked for the rest, so the side can save up for a dearer card.
///
/// WHAT IT SEES AND DOES is defined in <see cref="CommanderObsLayout"/>; this class only fills it in.
/// Decisions are requested by <see cref="MatchRunner"/> on its fixed decision tick (never by
/// Time.time), and the Academy is stepped manually right after, so observation → action happens
/// synchronously within one frame.
///
/// ANTI-THRASH. Re-issuing an identical order every second would restart marches and break melee
/// engagement. An order equal to the one in force (same kind, same absolute target hex/army, same
/// formation) is not re-sent; "Hold" means "carry on", not "stop" (stop = Move to your own hex).
///
/// HEURISTIC = THE SCRIPTED COMMANDER. When this agent's team is scripted (eval opponent, demo
/// recording, canary, watch), ML-Agents calls <see cref="Heuristic"/>, which asks
/// <see cref="ScriptedCommander"/> — so demonstrations are recorded through exactly the same
/// observation and action path the policy uses.
/// </summary>
public class CommanderAgent : Agent
{
    public AIArmy Army { get; private set; }
    public TeamType Team { get; private set; }
    public bool Scripted { get; private set; }

    private MatchRunner _runner;
    private BufferSensorComponent _armySensor, _zoneSensor;

    // ---- order memory (observed as "last action", and the anti-thrash key)
    public CommanderObsLayout.ActionType LastAction { get; private set; } = CommanderObsLayout.ActionType.Hold;
    public CommanderObsLayout.Formation LastFormation { get; private set; } = CommanderObsLayout.Formation.Square;
    private HexCoord _lastTargetHex;
    private int _lastTargetArmyId = -1;
    private int _ticksSinceOrder;
    private bool _hasOrder;

    // ---- observation staging (reused; also handed to the trajectory writer)
    private readonly float[] _vec = new float[CommanderObsLayout.VectorSize];
    private readonly float[] _armies = new float[CommanderObsLayout.MaxArmies * CommanderObsLayout.ArmyFeatureSize];
    private readonly float[] _zones = new float[CommanderObsLayout.MaxZones * CommanderObsLayout.ZoneFeatureSize];
    private readonly float[] _armyEntity = new float[CommanderObsLayout.ArmyFeatureSize];
    private readonly float[] _zoneEntity = new float[CommanderObsLayout.ZoneFeatureSize];
    private readonly int[] _actions = new int[4];
    private int _nArmies, _nZones;
    private RLTickContext.ArmySnap _self;

    private static readonly List<RLTickContext.ArmySnap> _sorted = new List<RLTickContext.ArmySnap>(32);

    /// <summary>Called by the runner before the GameObject is activated.</summary>
    public void Bind(MatchRunner runner, AIArmy army, bool scripted)
    {
        _runner = runner;
        Army = army;
        Team = army.Team;
        Scripted = scripted;
    }

    public override void Initialize()
    {
        MaxStep = 0;   // episodes end when the MATCH ends; the runner decides, never a step count
        foreach (var b in GetComponents<BufferSensorComponent>())
        {
            if (b.SensorName == CommanderObsLayout.ArmiesSensorName) _armySensor = b;
            else if (b.SensorName == CommanderObsLayout.ZonesSensorName) _zoneSensor = b;
        }
    }

    /// <summary>Advance the order clock; called by the runner once per decision tick.</summary>
    public void OnDecisionTick() => _ticksSinceOrder++;

    /// <summary>
    /// Copy this army's order in force onto its snapshot so TEAMMATES observe it (CommanderObsLayout.ArmyOrderSlot).
    /// Called by the runner once per tick after <see cref="RLTickContext.Build"/> and before any decision, so every
    /// army sees the orders as they stood at the end of the previous tick — never a half-updated mix. An attack
    /// points at where its target is known to be NOW (own side's knowledge only), else where it was ordered.
    /// </summary>
    public void PublishOrder(RLTickContext ctx)
    {
        RLTickContext.ArmySnap snap = ctx.Find(Army);
        if (snap == null || !_hasOrder || LastAction == CommanderObsLayout.ActionType.Hold) return;
        HexCoord target = _lastTargetHex;
        if (LastAction == CommanderObsLayout.ActionType.Attack)
        {
            List<RLTickContext.ArmySnap> known = ctx.EnemyKnown[(int)Team];
            for (int i = 0; i < known.Count; i++)
                if (known[i].Id == _lastTargetArmyId) { target = known[i].Hex; break; }
        }
        snap.HasOrder = true;
        snap.Order = LastAction;
        snap.OrderTarget = target;
    }

    // ================================================================== observations

    public override void CollectObservations(VectorSensor sensor)
    {
        RLTickContext ctx = _runner.Context;
        _self = ctx.Find(Army);
        System.Array.Clear(_vec, 0, _vec.Length);
        _nArmies = _nZones = 0;

        if (_self != null)
        {
            WriteSelfAndGlobal(ctx);
            WriteTerrain(ctx);
            WriteArmies(ctx);
            WriteZones(ctx);
        }

        sensor.AddObservation(_vec);
    }

    void WriteSelfAndGlobal(RLTickContext ctx)
    {
        int i = 0;
        TeamType enemy = BattleScore.Enemy(Team);
        int me = (int)Team, them = (int)enemy;

        // ---- self (27)
        _vec[i++] = _self.Count / 30f;
        _vec[i++] = _self.Health;
        _vec[i++] = _self.InCombat ? 1f : 0f;
        _vec[i++] = _self.Moving ? 1f : 0f;
        _vec[i++] = Mathf.Min(1f, _ticksSinceOrder / 10f);
        for (int a = 0; a < CommanderObsLayout.ActionTypeCount; a++) _vec[i++] = (int)LastAction == a ? 1f : 0f;
        for (int f = 0; f < CommanderObsLayout.FormationCount; f++) _vec[i++] = (int)LastFormation == f ? 1f : 0f;
        for (int c = 0; c < CommanderObsLayout.CapabilitySize; c++) _vec[i++] = _self.Capabilities[c];
        i = WriteRelative(_vec, i, _self.Hex, _runner.Grid.WorldToHex(_runner.Map.BaseOf(Team)));
        i = WriteRelative(_vec, i, _self.Hex, _runner.Grid.WorldToHex(_runner.Map.BaseOf(enemy)));

        // ---- global (21)
        int zoneCount = Mathf.Max(1, ctx.Zones.Count);
        _vec[i++] = BattleScore.Money(Team) / 100f;
        _vec[i++] = ctx.Income[me] / 2f;
        _vec[i++] = ctx.Income[them] / 2f;
        _vec[i++] = ctx.ZonesHeld[me] / (float)zoneCount;
        _vec[i++] = ctx.ZonesHeld[them] / (float)zoneCount;
        _vec[i++] = ctx.Zones.Count / 8f;
        // Team-wide strength and head count are PUBLIC in this game — the HUD's team health bars show both
        // sides' remaining strength and unit count to every player — so they stay exact under fog of war.
        _vec[i++] = BattleScore.Share(ctx.ArmyValue[me], ctx.ArmyValue[them]);
        _vec[i++] = BattleScore.Share(ctx.UnitCount[me], ctx.UnitCount[them]);
        _vec[i++] = ctx.RemainingFrac;
        _vec[i++] = ctx.RemainingSeconds / 600f;
        _vec[i++] = ctx.ElapsedFrac;
        _vec[i++] = ctx.ArmyCount[me] / 10f;
        _vec[i++] = ctx.EnemyKnown[me].Count / 10f;   // enemy armies it KNOWS of (fog of war), not the true count
        BattleEconomy eco = BattleEconomy.Instance;
        for (int c = 0; c < CommanderObsLayout.MaxCards; c++)
            _vec[i++] = eco != null && eco.Card(c) != null && eco.Wallet(Team).CanAfford(eco.Card(c).cost) ? 1f : 0f;
        for (int c = 0; c < CommanderObsLayout.MaxCards; c++)
            _vec[i++] = eco != null && eco.Card(c) != null && eco.IsProducing(Team, c) ? 1f : 0f;

        // ---- padding (reserved, §6): first slot = how much of this army is hidden in a bush; the rest stay zero
        _vec[CommanderObsLayout.SelfConcealedSlot] = _self.Concealed;
        // …the next two: the victory-points race (the win condition), own then enemy, as a share of the target.
        float target = Mathf.Max(1, VictoryPoints.Target);
        _vec[CommanderObsLayout.VictoryPointsSlot] = Mathf.Min(1f, ctx.Points[me] / target);
        _vec[CommanderObsLayout.VictoryPointsSlot + 1] = Mathf.Min(1f, ctx.Points[them] / target);
    }

    void WriteTerrain(RLTickContext ctx)
    {
        int i = CommanderObsLayout.SelfSize + CommanderObsLayout.GlobalSize + CommanderObsLayout.Padding;
        HexGrid grid = _runner.Grid;
        float selfY = grid.TryGetTile(_self.Hex, out HexTile selfTile) ? selfTile.SurfaceY : _self.Center.y;
        TeamType enemy = BattleScore.Enemy(Team);

        HexCoord[] disc = CommanderObsLayout.Disc;
        for (int d = 0; d < disc.Length; d++)
        {
            var abs = new HexCoord(_self.Hex.q + disc[d].q, _self.Hex.r + disc[d].r);
            if (grid.TryGetTile(abs, out HexTile t))
            {
                _vec[i++] = _runner.Map.Walkable(abs) ? 1f : 0f;
                _vec[i++] = Mathf.Clamp((t.SurfaceY - selfY) / 10f, -2f, 2f);
                // Enemy occupancy = the enemies this side has SPOTTED in that hex (fog of war).
                _vec[i++] = Mathf.Clamp((t.CountOf(Team) - ctx.SpottedEnemiesAt(Team, abs)) / 10f, -1f, 1f);
                // Bush cover: where an army can hide from spotting (static, precomputed by MapAnalysis).
                _vec[i++] = _runner.Map.BushCover(abs);
            }
            else
            {
                i += CommanderObsLayout.TerrainFeaturesPerCell;   // off the map: not walkable, no height, nobody, no bush
            }
        }
    }

    void WriteArmies(RLTickContext ctx)
    {
        // Nearest other armies first — beyond MaxArmies the farthest are dropped.
        _sorted.Clear();
        // Own armies exactly; enemy armies only as far as this side knows them (spotted now, or remembered).
        for (int a = 0; a < ctx.Armies.Count; a++)
            if (ctx.Armies[a] != _self && ctx.Armies[a].Team == Team) _sorted.Add(ctx.Armies[a]);
        List<RLTickContext.ArmySnap> known = ctx.EnemyKnown[(int)Team];
        for (int a = 0; a < known.Count; a++) _sorted.Add(known[a]);
        HexCoord me = _self.Hex;
        _sorted.Sort((x, y) => HexCoord.Distance(me, x.Hex).CompareTo(HexCoord.Distance(me, y.Hex)));

        int n = Mathf.Min(_sorted.Count, CommanderObsLayout.MaxArmies);
        for (int a = 0; a < n; a++)
        {
            RLTickContext.ArmySnap s = _sorted[a];
            System.Array.Clear(_armyEntity, 0, _armyEntity.Length);
            int i = 0;
            _armyEntity[i++] = s.Team != Team ? 1f : 0f;
            i = WriteRelative(_armyEntity, i, me, s.Hex);
            _armyEntity[i++] = s.Count / 30f;
            _armyEntity[i++] = s.Health;
            _armyEntity[i++] = s.InCombat ? 1f : 0f;
            _armyEntity[i++] = s.Moving ? 1f : 0f;
            for (int c = 0; c < CommanderObsLayout.CapabilitySize; c++) _armyEntity[i++] = s.Capabilities[c];
            // First reserved slot: how stale this information is (0 = in sight now, 1 = seen 30 s ago).
            _armyEntity[CommanderObsLayout.ArmySeenAgeSlot] =
                s.Team != Team ? Mathf.Clamp01(s.SeenAge / CommanderObsLayout.SeenAgeScale) : 0f;
            // Next reserved slots: a TEAMMATE's order in force and where it points, relative to me.
            if (s.Team == Team && s.HasOrder)
            {
                int o = CommanderObsLayout.ArmyOrderSlot;
                _armyEntity[o + 0] = s.Order == CommanderObsLayout.ActionType.Move ? 1f : 0f;
                _armyEntity[o + 1] = s.Order == CommanderObsLayout.ActionType.Attack ? 1f : 0f;
                _armyEntity[o + 2] = s.Order == CommanderObsLayout.ActionType.Retreat ? 1f : 0f;
                WriteRelative(_armyEntity, o + 3, me, s.OrderTarget);
            }

            _armySensor?.AppendObservation(_armyEntity);
            System.Array.Copy(_armyEntity, 0, _armies, a * CommanderObsLayout.ArmyFeatureSize, CommanderObsLayout.ArmyFeatureSize);
        }
        _nArmies = n;
    }

    void WriteZones(RLTickContext ctx)
    {
        float hex = _runner.Grid.GameplayHexSize;
        TeamType enemy = BattleScore.Enemy(Team);
        int n = Mathf.Min(ctx.Zones.Count, CommanderObsLayout.MaxZones);
        for (int z = 0; z < n; z++)
        {
            RLTickContext.ZoneSnap s = ctx.Zones[z];
            System.Array.Clear(_zoneEntity, 0, _zoneEntity.Length);
            int i = 0;
            i = WriteRelative(_zoneEntity, i, _self.Hex, s.Hex);
            _zoneEntity[i++] = s.Radius / hex / 4f;
            _zoneEntity[i++] = s.HasOwner && s.Owner == Team ? 1f : 0f;
            _zoneEntity[i++] = s.HasOwner && s.Owner == enemy ? 1f : 0f;
            _zoneEntity[i++] = s.HasOwner ? 0f : 1f;
            _zoneEntity[i++] = s.HasProgress && s.ProgressTeam == Team ? s.Progress : 0f;
            _zoneEntity[i++] = s.HasProgress && s.ProgressTeam == enemy ? s.Progress : 0f;
            _zoneEntity[i++] = s.Contested ? 1f : 0f;
            _zoneEntity[i++] = s.Inside(Team) / 30f;
            _zoneEntity[i++] = s.SpottedInside(enemy, Team) / 30f;   // spotted enemies only (fog of war)
            _zoneEntity[CommanderObsLayout.ZoneScoringSlot] = s.Scoring ? 1f : 0f;   // paying its owner (public on the HUD)

            _zoneSensor?.AppendObservation(_zoneEntity);
            System.Array.Copy(_zoneEntity, 0, _zones, z * CommanderObsLayout.ZoneFeatureSize, CommanderObsLayout.ZoneFeatureSize);
        }
        _nZones = n;
    }

    /// <summary>dq, dr, hex distance — all divided by <see cref="CommanderObsLayout.OffsetScale"/>.</summary>
    static int WriteRelative(float[] into, int i, HexCoord from, HexCoord to)
    {
        into[i++] = (to.q - from.q) / CommanderObsLayout.OffsetScale;
        into[i++] = (to.r - from.r) / CommanderObsLayout.OffsetScale;
        into[i++] = HexCoord.Distance(from, to) / CommanderObsLayout.OffsetScale;
        return i;
    }

    // ================================================================== masks

    public override void WriteDiscreteActionMask(IDiscreteActionMask mask)
    {
        RLTickContext ctx = _runner.Context;
        if (_self == null) _self = ctx.Find(Army);

        // Attack needs an enemy army to attack.
        bool anyEnemy = ctx.EnemyKnown[(int)Team].Count > 0;   // one it knows of — spotted or remembered
        if (!anyEnemy) mask.SetActionEnabled(0, (int)CommanderObsLayout.ActionType.Attack, false);

        // Target hexes: only walkable hexes on the map. (0,0) — "here" — is always legal.
        if (_self != null)
        {
            HexCoord[] disc = CommanderObsLayout.Disc;
            int selfIndex = CommanderObsLayout.SelfCellIndex;
            for (int d = 0; d < disc.Length; d++)
            {
                if (d == selfIndex) continue;
                var abs = new HexCoord(_self.Hex.q + disc[d].q, _self.Hex.r + disc[d].r);
                if (!_runner.Grid.Contains(abs) || !_runner.Map.Walkable(abs)) mask.SetActionEnabled(1, d, false);
            }
        }

        // Purchases: only the side's buyer (RLTickContext.IsBuyer), and only cards that exist, are affordable and are
        // not already in production.
        BattleEconomy eco = BattleEconomy.Instance;
        bool buyer = !_runner.Settings.singleBuyerPerSide || ctx.IsBuyer(_self);
        for (int c = 0; c < CommanderObsLayout.MaxCards; c++)
        {
            bool ok = buyer && eco != null && eco.Card(c) != null && eco.CanPurchase(Team, c);
            if (!ok) mask.SetActionEnabled(3, c + 1, false);
        }
    }

    // ================================================================== actions

    /// <summary>
    /// Raised once per decision with the army's hex at decision time and the four action indices
    /// (type, disc cell, formation, purchase). Presentation only — <see cref="RLDecisionOverlay"/> uses it to
    /// draw what the commander chose; nothing in the simulation listens, so it never affects play or hashes.
    /// </summary>
    public static event System.Action<CommanderAgent, HexCoord, int[]> Decided;

    public override void OnActionReceived(ActionBuffers actions)
    {
        ActionSegment<int> d = actions.DiscreteActions;
        _actions[0] = d[0]; _actions[1] = d[1]; _actions[2] = d[2]; _actions[3] = d[3];

        _runner.RecordDecision(this, _actions, _vec, _armies, _nArmies, _zones, _nZones);
        if (_self != null) Decided?.Invoke(this, _self.Hex, _actions);

        if (_self == null || Army == null || !Army.IsAlive) return;
        Execute((CommanderObsLayout.ActionType)_actions[0], _actions[1], (CommanderObsLayout.Formation)_actions[2], _actions[3]);
    }

    void Execute(CommanderObsLayout.ActionType type, int targetIndex, CommanderObsLayout.Formation formation, int purchase)
    {
        HexGrid grid = _runner.Grid;
        HexCoord[] disc = CommanderObsLayout.Disc;
        if (targetIndex < 0 || targetIndex >= disc.Length) targetIndex = CommanderObsLayout.SelfCellIndex;
        var targetHex = new HexCoord(_self.Hex.q + disc[targetIndex].q, _self.Hex.r + disc[targetIndex].r);

        switch (type)
        {
            case CommanderObsLayout.ActionType.Move:
            {
                if (SameOrder(type, targetHex, -1, formation)) break;
                Vector3 dest = targetIndex == CommanderObsLayout.SelfCellIndex || !grid.TryGetTile(targetHex, out HexTile tile)
                    ? _self.Center : tile.Center;
                IssueMove(dest, formation, FacingFor(dest));
                Remember(type, targetHex, -1, formation);
                break;
            }
            case CommanderObsLayout.ActionType.Retreat:
            {
                Vector3 home = _runner.Map.BaseOf(Team);
                HexCoord homeHex = grid.WorldToHex(home);
                if (SameOrder(type, homeHex, -1, formation)) break;
                IssueMove(home, formation, FacingAwayFrom(home));
                Remember(type, homeHex, -1, formation);
                break;
            }
            case CommanderObsLayout.ActionType.Attack:
            {
                RLTickContext.ArmySnap target = NearestEnemyTo(grid.HexToWorld(targetHex));
                if (target == null) break;
                if (SameOrder(type, target.Hex, target.Id, formation)) break;
                // A REMEMBERED army (out of sight) is attacked where it was last seen, as an attack-move with no
                // named target: the units must not home in on where it really is now. One in sight is attacked
                // like a player's right-click on it.
                bool inSight = !target.Remembered && target.Army != null && target.Army.Units.Count > 0;
                CommandBus.Instance.Submit(new AIAttackCommand(Army.Units, target.Center, inSight ? target.Army.Units : null));
                Remember(type, target.Hex, target.Id, formation);
                _runner.OnAttackOrder(Team, _self.Concealed);   // tactics summary: attacks out of cover
                break;
            }
            default:
                break;   // Hold: carry on with the order in force
        }

        if (purchase > 0 && (!_runner.Settings.singleBuyerPerSide || _runner.Context.IsBuyer(_self)))
        {
            int card = purchase - 1;
            BattleEconomy eco = BattleEconomy.Instance;
            if (eco != null && eco.CanPurchase(Team, card))
            {
                CommandBus.Instance.Submit(new PurchaseUnitCommand(Team, card));
                _runner.OnPurchase(Team, card);
            }
        }
    }

    private readonly List<Vector3> _slots = new List<Vector3>(32);
    private readonly List<UnitType> _slotTypes = new List<UnitType>(32);

    void IssueMove(Vector3 dest, CommanderObsLayout.Formation formation, Vector3 facing)
    {
        List<UnitController> units = Army.Units;
        // One block per unit type in its own spacing, each shaped by the chosen formation for its own count
        // (CompositeFormation); a single-type army gets exactly the plain formation.
        _slots.Clear(); _slotTypes.Clear();
        CompositeFormation.Build(units, dest, Vector3.Cross(Vector3.up, facing), facing,
            (n, lateral, depth) => FormationCalculator.CalculateColumns(Vector3.zero, facing, n,
                                       CommanderObsLayout.ColumnsFor(formation, n), lateral, depth),
            _slots, _slotTypes);
        CommandBus.Instance.Submit(new MoveFormationCommand(units, _slots, facing, _slotTypes));
    }

    /// <summary>Face the nearest enemy army when there is one, else the direction of travel.</summary>
    Vector3 FacingFor(Vector3 dest)
    {
        RLTickContext.ArmySnap enemy = NearestEnemyTo(dest);
        Vector3 f = enemy != null ? enemy.Center - dest : dest - _self.Center;
        f.y = 0f;
        if (f.sqrMagnitude < 1e-3f) f = Army.Units.Count > 0 ? Army.Units[0].transform.forward : Vector3.forward;
        f.y = 0f;
        return f.sqrMagnitude > 1e-6f ? f.normalized : Vector3.forward;
    }

    /// <summary>A retreat still faces the enemy: present a front while withdrawing.</summary>
    Vector3 FacingAwayFrom(Vector3 home)
    {
        RLTickContext.ArmySnap enemy = NearestEnemyTo(_self.Center);
        Vector3 f = enemy != null ? enemy.Center - home : _self.Center - home;
        f.y = 0f;
        return f.sqrMagnitude > 1e-6f ? f.normalized : Vector3.forward;
    }

    RLTickContext.ArmySnap NearestEnemyTo(Vector3 p)
    {
        RLTickContext ctx = _runner.Context;
        RLTickContext.ArmySnap best = null;
        float bestSq = float.MaxValue;
        List<RLTickContext.ArmySnap> known = ctx.EnemyKnown[(int)Team];   // only what it knows (fog of war)
        for (int i = 0; i < known.Count; i++)
        {
            RLTickContext.ArmySnap s = known[i];
            float dx = s.Center.x - p.x, dz = s.Center.z - p.z;
            float d = dx * dx + dz * dz;
            if (d < bestSq) { bestSq = d; best = s; }
        }
        return best;
    }

    bool SameOrder(CommanderObsLayout.ActionType type, HexCoord hex, int armyId, CommanderObsLayout.Formation f)
    {
        if (!_hasOrder || type != LastAction || f != LastFormation) return false;
        return type == CommanderObsLayout.ActionType.Attack ? armyId == _lastTargetArmyId : hex == _lastTargetHex;
    }

    void Remember(CommanderObsLayout.ActionType type, HexCoord hex, int armyId, CommanderObsLayout.Formation f)
    {
        LastAction = type;
        LastFormation = f;
        _lastTargetHex = hex;
        _lastTargetArmyId = armyId;
        _ticksSinceOrder = 0;
        _hasOrder = true;
    }

    // ================================================================== heuristic

    public override void Heuristic(in ActionBuffers actionsOut)
    {
        ActionSegment<int> d = actionsOut.DiscreteActions;
        RLTickContext ctx = _runner.Context;
        RLTickContext.ArmySnap self = _self ?? ctx.Find(Army);
        ScriptedCommander.Decide(this, self, ctx, _runner, out int a0, out int a1, out int a2, out int a3);
        d[0] = a0; d[1] = a1; d[2] = a2; d[3] = a3;
    }
}
