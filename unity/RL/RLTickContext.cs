using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// RLTickContext — one snapshot of the battle per decision tick, shared by every commander agent.
///
/// WHY A SNAPSHOT. Twenty armies each observing twenty armies would otherwise recompute every army's
/// centre, health and capabilities 400 times per tick — and <see cref="AIArmy.HealthFraction"/> does a
/// GetComponent per unit. The runner builds this once per decision tick (O(units + zones)), and every
/// agent's observation, mask and scripted heuristic reads it. It also guarantees all agents see the
/// SAME instant of the battle, whatever order ML-Agents happens to call them in.
///
/// Snapshot objects are pooled; nothing allocates after the first few ticks.
///
/// TWO KINDS OF TRUTH. <see cref="Armies"/>, <see cref="UnitCount"/>, <see cref="ArmyValue"/> and the zone
/// counts are the FULL state — for the reward, the critic, logging and the agent's own side. What a commander
/// may know about the ENEMY is the per-observer view built under fog of war
/// (<see cref="RLTrainingSettings.fogOfWar"/>): <see cref="EnemyKnown"/> (armies it has spotted, built from
/// the spotted members only, plus a short memory of armies seen recently), <see cref="SpottedEnemiesAt"/>
/// (spotted enemies per hex) and <see cref="ZoneSnap.SpottedInside"/>. Agents and the scripted commander
/// read only those for the enemy. With fog off the views simply equal the full state.
/// </summary>
public sealed class RLTickContext
{
    public sealed class ArmySnap
    {
        public AIArmy Army;
        public int Id;
        public TeamType Team;
        public Vector3 Center;
        public HexCoord Hex;
        public int Count;
        public float Health;
        public bool InCombat;
        public bool Moving;
        /// <summary>Fraction of the members standing in a bush (concealed from spotting). Own armies only observe it.</summary>
        public float Concealed;
        public readonly float[] Capabilities = new float[CommanderObsLayout.CapabilitySize];
        /// <summary>Seconds since the observer last saw this army (0 = in sight now). Only in <see cref="EnemyKnown"/>.</summary>
        public float SeenAge;
        /// <summary>Game time it was last seen (memory bookkeeping).</summary>
        public float LastSeen;
        /// <summary>A remembered army the observer cannot see right now: its data is where/what it was.</summary>
        public bool Remembered => SeenAge > 0f;

        // ---- the order in force (own-side snapshots only; published by MatchRunner from the army's agent
        //      right after Build, so teammates observe it — CommanderObsLayout.ArmyOrderSlot)
        public bool HasOrder;
        public CommanderObsLayout.ActionType Order;
        public HexCoord OrderTarget;
    }

    public struct ZoneSnap
    {
        public CaptureZone Zone;
        public Vector3 Center;
        public HexCoord Hex;
        public float Radius;
        public bool HasOwner;
        public TeamType Owner;
        public bool HasProgress;
        public TeamType ProgressTeam;
        public float Progress;
        public bool Contested;
        /// <summary>Held and paying its owner this second (<see cref="VictoryPoints.PayingZones"/> rule).</summary>
        public bool Scoring;
        public int RedInside, BlueInside;
        /// <summary>Red units inside that BLUE has spotted, and Blue units inside that RED has spotted.</summary>
        public int RedSpottedByBlue, BlueSpottedByRed;
        public int Inside(TeamType t) => t == TeamType.Red ? RedInside : BlueInside;
        /// <summary>Units of <paramref name="t"/> inside, as far as <paramref name="observer"/> knows.</summary>
        public int SpottedInside(TeamType t, TeamType observer)
            => t == observer ? Inside(t) : (t == TeamType.Red ? RedSpottedByBlue : BlueSpottedByRed);
    }

    public int Tick;
    public int TicksPerSecond;
    public float RemainingFrac, RemainingSeconds, ElapsedFrac;

    public readonly List<ArmySnap> Armies = new List<ArmySnap>(32);
    public readonly List<ZoneSnap> Zones = new List<ZoneSnap>(8);
    public readonly int[] ArmyCount = new int[2];
    public readonly int[] UnitCount = new int[2];
    public readonly float[] ArmyValue = new float[2];
    public readonly float[] Income = new float[2];
    public readonly int[] ZonesHeld = new int[2];
    /// <summary>Victory points per side (<see cref="VictoryPoints"/>) — public on the HUD, so exact under fog.</summary>
    public readonly int[] Points = new int[2];

    /// <summary>Per-team count of armies the scripted commander has already sent to each zone this tick.</summary>
    public readonly Dictionary<CaptureZone, int>[] ZoneClaims = { new Dictionary<CaptureZone, int>(), new Dictionary<CaptureZone, int>() };

    /// <summary>Per OBSERVER team: the enemy armies it knows about — spotted now (SeenAge 0) or remembered.</summary>
    public readonly List<ArmySnap>[] EnemyKnown = { new List<ArmySnap>(16), new List<ArmySnap>(16) };
    /// <summary>Per observer team: enemy armies it has in sight right now (not counting memories).</summary>
    public readonly int[] EnemyArmiesInSight = new int[2];
    /// <summary>Per observer team: number of SPOTTED enemy units standing in each hex.</summary>
    public readonly Dictionary<HexCoord, int>[] SpottedEnemies = { new Dictionary<HexCoord, int>(), new Dictionary<HexCoord, int>() };

    public int SpottedEnemiesAt(TeamType observer, HexCoord hex)
        => SpottedEnemies[(int)observer].TryGetValue(hex, out int n) ? n : 0;

    public bool FogOfWar { get; private set; }
    private float _memorySeconds = 30f;
    private float _now;
    // Per observer: enemy army id → what it last saw of it. Owned here (not pooled with the frame snaps).
    private readonly Dictionary<int, ArmySnap>[] _memory = { new Dictionary<int, ArmySnap>(), new Dictionary<int, ArmySnap>() };
    private readonly List<int> _forget = new List<int>(8);
    private readonly Stack<ArmySnap> _memoryPool = new Stack<ArmySnap>();
    private readonly List<UnitController> _visibleMembers = new List<UnitController>(64);

    private readonly List<ArmySnap> _pool = new List<ArmySnap>(32);
    private readonly List<UnitController> _inside = new List<UnitController>(64);

    /// <summary>Fog of war on/off and how long an army is remembered after it drops out of sight.</summary>
    public void Configure(bool fogOfWar, float memorySeconds)
    {
        FogOfWar = fogOfWar;
        _memorySeconds = Mathf.Max(0f, memorySeconds);
    }

    /// <summary>A new match: nobody remembers the previous one.</summary>
    public void ResetKnowledge()
    {
        for (int t = 0; t < 2; t++)
        {
            foreach (ArmySnap m in _memory[t].Values) _memoryPool.Push(m);
            _memory[t].Clear();
            EnemyKnown[t].Clear();
            SpottedEnemies[t].Clear();
        }
    }

    public void Build(HexGrid grid, int tick, int tps, MatchTimer timer)
    {
        Tick = tick;
        TicksPerSecond = tps;
        if (timer != null && timer.MatchSeconds > 0)
        {
            RemainingSeconds = timer.SecondsRemaining;
            RemainingFrac = timer.SecondsRemaining / (float)timer.MatchSeconds;
            ElapsedFrac = 1f - RemainingFrac;
        }

        // ---- armies
        _pool.AddRange(Armies);
        Armies.Clear();
        ArmyCount[0] = ArmyCount[1] = 0;
        List<AIArmy> all = ArmyRegistry.Armies;
        for (int i = 0; i < all.Count; i++)
        {
            AIArmy a = all[i];
            a.Prune();
            if (a.Units.Count == 0) continue;
            ArmySnap s = Rent();
            Fill(s, a, grid);
            Armies.Add(s);
            ArmyCount[(int)a.Team]++;
        }

        // ---- units / value (+ what each side has spotted of the other, per hex)
        _now = Time.time;
        UnitCount[0] = UnitCount[1] = 0;
        SpottedEnemies[0].Clear();
        SpottedEnemies[1].Clear();
        List<UnitController> units = UnitRegistry.All;
        for (int i = 0; i < units.Count; i++)
        {
            UnitController u = units[i];
            if (u == null) continue;
            UnitCount[(int)u.TeamType]++;
            if (u.Health != null && u.Health.IsDead) continue;
            TeamType observer = BattleScore.Enemy(u.TeamType);
            if (!Spotted(u, observer)) continue;
            HexCoord h = grid.WorldToHex(u.transform.position);
            Dictionary<HexCoord, int> map = SpottedEnemies[(int)observer];
            map.TryGetValue(h, out int n);
            map[h] = n + 1;
        }

        // ---- what each side knows of the other's armies
        BuildEnemyKnowledge(TeamType.Red, grid);
        BuildEnemyKnowledge(TeamType.Blue, grid);
        ArmyValue[0] = BattleScore.ArmyValue(TeamType.Red);
        ArmyValue[1] = BattleScore.ArmyValue(TeamType.Blue);
        Income[0] = BattleScore.Income(TeamType.Red);
        Income[1] = BattleScore.Income(TeamType.Blue);
        ZonesHeld[0] = BattleScore.ZonesHeld(TeamType.Red);
        ZonesHeld[1] = BattleScore.ZonesHeld(TeamType.Blue);
        Points[0] = VictoryPoints.Of(TeamType.Red);
        Points[1] = VictoryPoints.Of(TeamType.Blue);

        // ---- zones
        Zones.Clear();
        IReadOnlyList<CaptureZone> zones = CaptureZoneRegistry.All;
        for (int i = 0; i < zones.Count; i++)
        {
            CaptureZone z = zones[i];
            if (z == null) continue;
            var snap = new ZoneSnap
            {
                Zone = z,
                Center = z.transform.position,
                Hex = grid.WorldToHex(z.transform.position),
                Radius = z.Radius,
                HasOwner = z.HasOwner,
                Owner = z.Owner,
                HasProgress = z.HasProgress,
                ProgressTeam = z.ProgressTeam,
                Progress = z.Progress,
                Contested = z.IsContested,
                Scoring = z.HasOwner && (VictoryPoints.ContestedZonesScore || z.IsScoring),
            };
            UnitSpatialGrid.Query(snap.Center, snap.Radius, _inside);
            for (int u = 0; u < _inside.Count; u++)
            {
                UnitController inside = _inside[u];
                if (inside == null) continue;
                if (inside.TeamType == TeamType.Red)
                {
                    snap.RedInside++;
                    if (Spotted(inside, TeamType.Blue)) snap.RedSpottedByBlue++;
                }
                else
                {
                    snap.BlueInside++;
                    if (Spotted(inside, TeamType.Red)) snap.BlueSpottedByRed++;
                }
            }
            Zones.Add(snap);
        }

        ZoneClaims[0].Clear();
        ZoneClaims[1].Clear();
    }

    // A memory is refuted when the observer's own troops stand this close to where the army was seen and still
    // do not see it. (Merely having the spot in view is not enough: an army that stepped into a bush right
    // there is still there, and a player would know it.)
    private const float RefuteRadius = 20f;

    bool OwnUnitsNear(TeamType observer, Vector3 point, float radius)
    {
        UnitSpatialGrid.Query(point, radius, _inside);
        for (int i = 0; i < _inside.Count; i++)
            if (_inside[i] != null && _inside[i].TeamType == observer) return true;
        return false;
    }

    bool Spotted(UnitController u, TeamType observer)
        => !FogOfWar || u.TeamType == observer || VisibilitySystem.IsVisibleToTeam(u, observer);

    /// <summary>
    /// <paramref name="observer"/>'s picture of the enemy armies: for every enemy army with at least one SPOTTED
    /// unit, a snapshot of the spotted units only (so a block half hidden by a crest reads as half its size);
    /// then every army seen within <see cref="RLTrainingSettings.enemyMemorySeconds"/> but not in sight now,
    /// with its last-seen data and age. A memory is dropped early when the observer's own troops reach the spot
    /// it was seen at and it is not there any more.
    /// </summary>
    void BuildEnemyKnowledge(TeamType observer, HexGrid grid)
    {
        int o = (int)observer;
        TeamType enemy = BattleScore.Enemy(observer);
        List<ArmySnap> known = EnemyKnown[o];
        known.Clear();
        EnemyArmiesInSight[o] = 0;
        Dictionary<int, ArmySnap> memory = _memory[o];

        for (int a = 0; a < Armies.Count; a++)
        {
            ArmySnap full = Armies[a];
            if (full.Team != enemy) continue;

            _visibleMembers.Clear();
            List<UnitController> members = full.Army.Units;
            for (int i = 0; i < members.Count; i++)
                if (members[i] != null && Spotted(members[i], observer)) _visibleMembers.Add(members[i]);
            if (_visibleMembers.Count == 0) continue;

            if (!memory.TryGetValue(full.Id, out ArmySnap seen))
            {
                seen = _memoryPool.Count > 0 ? _memoryPool.Pop() : new ArmySnap();
                memory[full.Id] = seen;
            }
            Fill(seen, full.Army, _visibleMembers, grid);
            seen.LastSeen = _now;
        }

        _forget.Clear();
        foreach (KeyValuePair<int, ArmySnap> kv in memory)
        {
            ArmySnap m = kv.Value;
            m.SeenAge = _now - m.LastSeen;
            if (m.SeenAge <= 0f)
            {
                m.SeenAge = 0f;
                known.Add(m);
                EnemyArmiesInSight[o]++;
                continue;
            }
            bool expired = !FogOfWar || m.SeenAge > _memorySeconds;
            bool refuted = FogOfWar && OwnUnitsNear(observer, m.Center, RefuteRadius);
            if (expired || refuted) _forget.Add(kv.Key);
            else known.Add(m);
        }
        for (int i = 0; i < _forget.Count; i++)
        {
            _memoryPool.Push(memory[_forget[i]]);
            memory.Remove(_forget[i]);
        }
    }

    public ArmySnap Find(AIArmy army)
    {
        for (int i = 0; i < Armies.Count; i++) if (Armies[i].Army == army) return Armies[i];
        return null;
    }

    /// <summary>
    /// The side's BUYER this tick: its lowest-id living army. One army per side owns the purchase decision — the policy's
    /// purchase branch is masked for every other army (<see cref="RLTrainingSettings.singleBuyerPerSide"/>) and the
    /// scripted commander has always bought this way. With a buy option on EVERY army, saving up was all but impossible:
    /// all of them had to pick "nothing" every second until the dearer card was affordable (decision 18.10). O(armies).
    /// </summary>
    public bool IsBuyer(ArmySnap self)
    {
        if (self == null) return false;
        for (int i = 0; i < Armies.Count; i++)
            if (Armies[i].Team == self.Team && Armies[i].Id < self.Id) return false;
        return true;
    }

    ArmySnap Rent()
    {
        if (_pool.Count == 0) return new ArmySnap();
        ArmySnap s = _pool[_pool.Count - 1];
        _pool.RemoveAt(_pool.Count - 1);
        return s;
    }

    static readonly float[] _capScratch = new float[CommanderObsLayout.CapabilitySize];

    static void Fill(ArmySnap s, AIArmy a, HexGrid grid) => Fill(s, a, a.Units, grid);

    /// <summary>Fill <paramref name="s"/> from <paramref name="members"/> — the whole army, or the part of it
    /// an observer can see.</summary>
    static void Fill(ArmySnap s, AIArmy a, List<UnitController> members, HexGrid grid)
    {
        s.Army = a;
        s.Id = a.Id;
        s.Team = a.Team;
        s.Count = members.Count;
        s.SeenAge = 0f;
        s.HasOrder = false;   // pooled snapshots: never carry an order into an enemy view or a new tick
        s.InCombat = false;
        s.Moving = false;
        for (int c = 0; c < s.Capabilities.Length; c++) s.Capabilities[c] = 0f;

        Vector3 centre = Vector3.zero;
        float health = 0f;
        int concealed = 0;
        for (int i = 0; i < members.Count; i++)
        {
            UnitController u = members[i];
            centre += u.transform.position;
            // UnitVisuals caches the UnitConcealment reference; disabled (fog off) concealment counts as none.
            UnitConcealment hide = u.Visuals != null ? u.Visuals.Concealment : null;
            if (hide != null && hide.isActiveAndEnabled && hide.IsConcealed) concealed++;
            Health h = u.Health;
            health += h != null && h.Max > 0f ? Mathf.Clamp01(h.Current / h.Max) : 1f;
            if (u.IsInCombat) s.InCombat = true;
            if (u.IsMoving || u.IsCharging) s.Moving = true;
            CommanderObsLayout.WriteCapabilities(u, _capScratch, 0);
            for (int c = 0; c < _capScratch.Length; c++) s.Capabilities[c] += _capScratch[c];
        }
        float n = Mathf.Max(1, members.Count);
        s.Center = centre / n;
        s.Health = health / n;
        s.Concealed = concealed / n;
        for (int c = 0; c < s.Capabilities.Length; c++) s.Capabilities[c] /= n;
        s.Hex = grid.WorldToHex(s.Center);
    }
}
