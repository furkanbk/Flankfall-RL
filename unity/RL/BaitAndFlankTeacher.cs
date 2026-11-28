using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// BaitAndFlankTeacher — the BaitAndFlank style of the scripted commander (<see cref="ScriptedStyle"/>): a
/// teacher for the coordinated play the rush teacher never shows (Training/runs/DECISIONS.md, 01–02.10).
///
/// THE PLAN, rebuilt once per decision tick per side (cheap: a handful of armies and zones):
///   • TARGET ZONE — the zone not securely held that is nearest the side's centre. The whole side works ONE zone
///     at a time (the rush spreads over all of them).
///   • BAIT — the army nearest that zone. It plays the RUSH logic (walk in, capture, fight by the Utility AI),
///     so it is exactly what an opponent expects to see.
///   • FLANKERS — every other army. Each goes to a STAGING hex beside the zone, off the line from the enemy's
///     base (so an enemy walking to the zone does not walk into it), slightly on its own side, preferring bush
///     cover (<see cref="MapAnalysis.BushCover"/>). Flankers are split over the two sides by where they already
///     are, so two or more arrive from different directions — a pincer.
///   • TRIGGER — the first known enemy army inside or next to the zone, or the one fighting the bait. All
///     flankers attack it at once. Without a trigger they wait; after <see cref="WaitSeconds"/> at the staging
///     hex with the zone still not ours they walk in and help capture (a teacher must not demonstrate passivity).
///   • A flanker in melee is never pulled out (the Utility AI's rule). A side with one army plays the rush.
///   • GARRISONS (11.10): an army holding one of the side's flags (<see cref="ScriptedCommander.IsGarrison"/>) takes no
///     part in the plan — the rush logic keeps it on its flag — and a held flag with nobody of ours inside is a
///     target again, so the plan walks back to re-occupy it.
///
/// Same information as the policy: own armies exactly, enemies only as known under fog (spotted / remembered),
/// enemy base position (public — the deployment areas are drawn on the map). Outputs are legal actions in the
/// policy's own action space, so its games are valid demonstrations. Per-match memory (staging hexes, arrival
/// ticks) is cleared when the tick counter restarts. Nothing here is networked.
/// </summary>
public static class BaitAndFlankTeacher
{
    /// <summary>Seconds a flanker waits at its staging hex for an enemy before helping to capture.</summary>
    public const float WaitSeconds = 30f;
    /// <summary>Hexes around the zone edge in which an enemy army triggers the strike.</summary>
    const int TriggerMarginHexes = 2;

    private sealed class Plan
    {
        public int Tick = -1;
        public bool Valid;
        public RLTickContext.ZoneSnap Zone;
        public int BaitId;
        public RLTickContext.ArmySnap Trigger;
        public readonly HexCoord[] Staging = new HexCoord[2];
        public readonly Dictionary<int, int> SideOf = new Dictionary<int, int>();
    }

    private static readonly Plan[] _plans = { new Plan(), new Plan() };
    private static readonly Dictionary<CaptureZone, HexCoord[]>[] _stagingCache =
        { new Dictionary<CaptureZone, HexCoord[]>(), new Dictionary<CaptureZone, HexCoord[]>() };
    private static readonly Dictionary<int, int> _arrivedTick = new Dictionary<int, int>();
    private static readonly List<RLTickContext.ArmySnap> _own = new List<RLTickContext.ArmySnap>(16);
    private static int _lastTick = -1;

    /// <summary>
    /// The decision for <paramref name="self"/>, or false to let the rush logic decide (the bait, a lone army, or
    /// no zone left to take). On false the outputs are the "hold" defaults the rush logic starts from.
    /// </summary>
    public static bool Decide(RLTickContext.ArmySnap self, RLTickContext ctx, MatchRunner runner,
                              out int actionType, out int target, out int formation)
    {
        actionType = (int)CommanderObsLayout.ActionType.Hold;
        target = CommanderObsLayout.SelfCellIndex;
        formation = (int)CommanderObsLayout.Formation.Square;

        if (ctx.Tick < _lastTick) NewMatch();
        _lastTick = ctx.Tick;
        if (ScriptedCommander.IsGarrison(self, ctx, runner, out _)) return false;

        Plan plan = PlanFor(self.Team, ctx, runner);
        if (!plan.Valid || self.Id == plan.BaitId) return false;

        // In melee: never yank an engaged army out (carry on).
        if (self.InCombat) return true;

        // Strike: everyone at once on whatever engages the bait or enters the zone.
        if (plan.Trigger != null)
        {
            _arrivedTick.Remove(self.Id);
            actionType = (int)CommanderObsLayout.ActionType.Attack;
            target = ScriptedCommander.BestCellToward(self.Hex, plan.Trigger.Hex, runner);
            formation = (int)CommanderObsLayout.Formation.Line;
            return true;
        }

        plan.SideOf.TryGetValue(self.Id, out int side);
        HexCoord staging = plan.Staging[side];
        int dist = HexCoord.Distance(self.Hex, staging);
        if (dist > 1)
        {
            _arrivedTick.Remove(self.Id);
            actionType = (int)CommanderObsLayout.ActionType.Move;
            target = ScriptedCommander.BestCellToward(self.Hex, staging, runner);
            formation = dist > 3 ? (int)CommanderObsLayout.Formation.Column : (int)CommanderObsLayout.Formation.Square;
            return true;
        }

        // At the staging hex: wait in ambush — but not forever.
        if (!_arrivedTick.TryGetValue(self.Id, out int arrived)) { arrived = ctx.Tick; _arrivedTick[self.Id] = arrived; }
        float waited = (ctx.Tick - arrived) / (float)Mathf.Max(1, ctx.TicksPerSecond);
        bool zoneOurs = plan.Zone.HasOwner && plan.Zone.Owner == self.Team;
        if (waited > WaitSeconds && !zoneOurs)
        {
            actionType = (int)CommanderObsLayout.ActionType.Move;
            target = ScriptedCommander.BestCellToward(self.Hex, plan.Zone.Hex, runner);
            formation = (int)CommanderObsLayout.Formation.Square;
        }
        return true;   // waiting = Hold (carry on standing at the staging hex)
    }

    static void NewMatch()
    {
        _stagingCache[0].Clear();
        _stagingCache[1].Clear();
        _arrivedTick.Clear();
        _plans[0].Tick = _plans[1].Tick = -1;
    }

    // ------------------------------------------------------------------ the side's plan

    static Plan PlanFor(TeamType team, RLTickContext ctx, MatchRunner runner)
    {
        Plan plan = _plans[(int)team];
        if (plan.Tick == ctx.Tick) return plan;
        plan.Tick = ctx.Tick;
        plan.Valid = false;
        plan.Trigger = null;
        plan.SideOf.Clear();

        _own.Clear();
        Vector3 centre = Vector3.zero;
        for (int i = 0; i < ctx.Armies.Count; i++)
        {
            RLTickContext.ArmySnap a = ctx.Armies[i];
            if (a.Team != team || ScriptedCommander.IsGarrison(a, ctx, runner, out _)) continue;   // holding a flag
            _own.Add(a); centre += a.Center;
        }
        if (_own.Count < 2) return plan;
        centre /= _own.Count;
        HexCoord centreHex = runner.Grid.WorldToHex(centre);

        // Target zone: not securely held, nearest the side's centre.
        TeamType enemy = BattleScore.Enemy(team);
        int bestScore = int.MaxValue, zoneIndex = -1;
        for (int i = 0; i < ctx.Zones.Count; i++)
        {
            RLTickContext.ZoneSnap z = ctx.Zones[i];
            bool threatened = z.SpottedInside(enemy, team) > 0 || (z.HasProgress && z.ProgressTeam == enemy);
            bool garrisoned = !runner.Settings.scriptedGarrisonHeldZones || z.Inside(team) > 0;
            if (z.HasOwner && z.Owner == team && !threatened && garrisoned) continue;
            int d = HexCoord.Distance(centreHex, z.Hex);
            if (d < bestScore) { bestScore = d; zoneIndex = i; }
        }
        if (zoneIndex < 0) return plan;
        plan.Zone = ctx.Zones[zoneIndex];

        // Bait: the army nearest the zone (ties → lower id, deterministic).
        RLTickContext.ArmySnap bait = null;
        int baitDist = int.MaxValue;
        foreach (RLTickContext.ArmySnap a in _own)
        {
            int d = HexCoord.Distance(a.Hex, plan.Zone.Hex);
            if (d < baitDist || (d == baitDist && bait != null && a.Id < bait.Id)) { baitDist = d; bait = a; }
        }
        plan.BaitId = bait.Id;

        // Staging hexes (one per side of the approach line), cached per zone for the match.
        if (!_stagingCache[(int)team].TryGetValue(plan.Zone.Zone, out HexCoord[] staging))
        {
            staging = ComputeStaging(plan.Zone, team, runner);
            _stagingCache[(int)team][plan.Zone.Zone] = staging;
        }
        plan.Staging[0] = staging[0];
        plan.Staging[1] = staging[1];

        // Flankers split over the two sides by where they stand now (lateral offset from the approach line).
        Vector3 axis, lateral;
        Axes(plan.Zone, team, runner, out axis, out lateral);
        int flankers = 0;
        foreach (RLTickContext.ArmySnap a in _own) if (a.Id != bait.Id) flankers++;
        // Those right of the approach line go to side 0, left to side 1; a single flanker takes its own side.
        foreach (RLTickContext.ArmySnap a in _own)
        {
            if (a.Id == bait.Id) continue;
            float lat = Vector3.Dot(a.Center - plan.Zone.Center, lateral);
            plan.SideOf[a.Id] = lat >= 0f ? 0 : 1;
        }
        BalanceSides(plan, flankers);

        // Trigger: the known enemy army nearest the zone within its edge + margin, else the one fighting the bait.
        float hex = runner.Grid.GameplayHexSize;
        float reach = plan.Zone.Radius + TriggerMarginHexes * hex;
        float bestSq = reach * reach;
        List<RLTickContext.ArmySnap> known = ctx.EnemyKnown[(int)team];
        for (int i = 0; i < known.Count; i++)
        {
            float sq = PlanarSq(known[i].Center, plan.Zone.Center);
            if (sq <= bestSq) { bestSq = sq; plan.Trigger = known[i]; }
        }
        if (plan.Trigger == null && bait.InCombat)
        {
            float near = 3f * hex;
            bestSq = near * near;
            for (int i = 0; i < known.Count; i++)
            {
                float sq = PlanarSq(known[i].Center, bait.Center);
                if (sq <= bestSq) { bestSq = sq; plan.Trigger = known[i]; }
            }
        }

        plan.Valid = true;
        return plan;
    }

    /// <summary>With 2+ flankers make sure both sides get at least one, so the strike comes from two directions.</summary>
    static void BalanceSides(Plan plan, int flankers)
    {
        if (flankers < 2) return;
        int onSide0 = 0;
        foreach (var kv in plan.SideOf) if (kv.Value == 0) onSide0++;
        if (onSide0 != 0 && onSide0 != flankers) return;
        int move = onSide0 == 0 ? 0 : 1;   // everyone is on side (1 − move): send the highest-id one across
        int pick = -1;
        foreach (var kv in plan.SideOf) if (kv.Key > pick) pick = kv.Key;
        plan.SideOf[pick] = move;
    }

    /// <summary>axis = from the enemy base through the zone (the enemy's approach); lateral = perpendicular.</summary>
    static void Axes(RLTickContext.ZoneSnap zone, TeamType team, MatchRunner runner, out Vector3 axis, out Vector3 lateral)
    {
        axis = zone.Center - runner.Map.BaseOf(BattleScore.Enemy(team));
        axis.y = 0f;
        if (axis.sqrMagnitude < 1e-3f) { axis = runner.Map.BaseOf(team) - zone.Center; axis.y = 0f; }
        axis = axis.sqrMagnitude > 1e-6f ? axis.normalized : Vector3.forward;
        lateral = new Vector3(-axis.z, 0f, axis.x);
    }

    /// <summary>
    /// Best walkable hex on each side of the approach line, in a ring just outside the zone: prefer bush cover,
    /// then being well to the side, then being a little on our side of the zone (the enemy arrives from beyond it).
    /// </summary>
    static HexCoord[] ComputeStaging(RLTickContext.ZoneSnap zone, TeamType team, MatchRunner runner)
    {
        Axes(zone, team, runner, out Vector3 axis, out Vector3 lateral);
        float hex = runner.Grid.GameplayHexSize;
        float rMin = zone.Radius + 0.5f * hex, rMax = zone.Radius + 3.5f * hex, span = rMax;
        var result = new HexCoord[] { zone.Hex, zone.Hex };
        var best = new float[] { float.MinValue, float.MinValue };

        IReadOnlyList<HexTile> tiles = runner.Map.ReachableTiles;
        for (int i = 0; i < tiles.Count; i++)
        {
            HexTile t = tiles[i];
            Vector3 off = t.Center - zone.Center;
            off.y = 0f;
            float d = off.magnitude;
            if (d < rMin || d > rMax || !runner.Map.Walkable(t.Coord)) continue;
            float lat = Vector3.Dot(off, lateral), along = Vector3.Dot(off, axis);
            int side = lat >= 0f ? 0 : 1;
            float score = 3f * runner.Map.BushCover(t.Coord)
                        + Mathf.Abs(lat) / span
                        - 0.5f * Mathf.Abs(along - 0.3f * zone.Radius) / span;
            if (score > best[side]) { best[side] = score; result[side] = t.Coord; }
        }
        return result;
    }

    static float PlanarSq(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return dx * dx + dz * dz;
    }
}
