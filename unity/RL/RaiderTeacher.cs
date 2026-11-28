using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// RaiderTeacher — the Raider style of the scripted commander (<see cref="ScriptedStyle"/>, decision 14.10): the rush,
/// plus ONE fast army that raids the enemy's zones. It shows the policy what no other scripted style does — a threat
/// to the zones behind its own lines — so the policy has to learn to keep its flags garrisoned, answer an intruder,
/// and punish a side that has split its force.
///
/// THE RAIDER, chosen once per decision tick per side (cheap: a handful of armies):
///   • WHO — the fastest army of the side (capability slot 0 = move speed), ties → lower id, that is not a garrison and
///     has more than one unit (the ruler stays home). Only while the side has at least <see cref="MinArmies"/> armies,
///     so the rush keeps a main force. The choice sticks for the match while that army lives.
///   • WHERE — the enemy-OWNED zone with the fewest known enemy units inside, nearer the raider first. A contested flag
///     pays nobody (VictoryPoints), so merely standing in it cuts the enemy's income; if nobody defends it, standing in
///     it also captures it. Before the enemy owns anything: the zone nearest the ENEMY base that we do not own, to
///     spoil its first capture.
///   • HOW — the in-game Utility AI's fight judgement, as for every other army: back off when it says the raider is
///     outmatched, attack a known enemy on or right next to the target zone, never yank an engaged army out of melee;
///     otherwise walk to the zone and stand in it. After backing off it simply raids again on a later tick.
///   • A raider that captured its zone becomes that zone's garrison (<see cref="ScriptedCommander.IsGarrison"/> runs
///     first), so it holds what it took.
///
/// Same information as the policy: own armies exactly, enemies only as known under fog (spotted / remembered), zone
/// ownership (public on the HUD) and the enemy base position (public). Outputs are legal actions in the policy's own
/// action space. Training opponent only: no demonstrations are recorded with it. Per-match memory (the raider's id)
/// is cleared when the tick counter restarts. Nothing here is networked.
/// </summary>
public static class RaiderTeacher
{
    /// <summary>Armies the side needs before it detaches a raider (the rest stays the main force).</summary>
    public const int MinArmies = 3;
    /// <summary>Hexes around the target zone's edge in which a known enemy army is attacked rather than walked past.</summary>
    const int DefenderMarginHexes = 2;

    private static readonly int[] _raiderId = { -1, -1 };
    private static readonly int[] _planTick = { -1, -1 };
    private static readonly List<AIArmy> _enemies = new List<AIArmy>(16);
    private static int _lastTick = -1;

    /// <summary>
    /// The decision for <paramref name="self"/> if it is its side's raider, or false to let the rush logic decide.
    /// On false the outputs are the "hold" defaults the rush logic starts from.
    /// </summary>
    public static bool Decide(RLTickContext.ArmySnap self, RLTickContext ctx, MatchRunner runner,
                              out int actionType, out int target, out int formation)
    {
        actionType = (int)CommanderObsLayout.ActionType.Hold;
        target = CommanderObsLayout.SelfCellIndex;
        formation = (int)CommanderObsLayout.Formation.Square;

        if (ctx.Tick < _lastTick) NewMatch();
        _lastTick = ctx.Tick;

        if (RaiderOf(self.Team, ctx, runner) != self.Id) return false;
        if (self.InCombat) return true;   // the Utility AI's rule: never yank an engaged army out of melee

        TeamType team = self.Team;
        if (!PickTarget(self, ctx, runner, out RLTickContext.ZoneSnap zone)) return false;   // nothing to raid: rush

        // Fight judgement: the Utility AI's, on the enemies this side can see right now.
        _enemies.Clear();
        List<RLTickContext.ArmySnap> known = ctx.EnemyKnown[(int)team];
        for (int i = 0; i < known.Count; i++)
            if (!known[i].Remembered && known[i].Army != null) _enemies.Add(known[i].Army);
        UtilityScorer.Verdict v = UtilityScorer.Score(self.Army, _enemies, ScriptedCommander.EngagementRange(self.Army, runner));
        if (v.Action == AIActionType.Retreat)
        {
            actionType = (int)CommanderObsLayout.ActionType.Retreat;
            formation = (int)CommanderObsLayout.Formation.Line;
            return true;
        }

        // A known enemy on the target zone or right up to its edge: attack it (a raid that ignores the defender stalls).
        float reach = zone.Radius + DefenderMarginHexes * runner.Grid.GameplayHexSize;
        float best = reach * reach;
        RLTickContext.ArmySnap defender = null;
        for (int i = 0; i < known.Count; i++)
        {
            if (known[i].Remembered) continue;
            float sq = PlanarSq(known[i].Center, zone.Center);
            if (sq <= best) { best = sq; defender = known[i]; }
        }
        if (defender != null)
        {
            actionType = (int)CommanderObsLayout.ActionType.Attack;
            target = ScriptedCommander.BestCellToward(self.Hex, defender.Hex, runner);
            formation = (int)CommanderObsLayout.Formation.Line;
            return true;
        }

        // Walk to the zone and stand in it: inside, Hold IS the contest (and the capture, if nobody defends it).
        if (PlanarSq(self.Center, zone.Center) >= (zone.Radius * 0.6f) * (zone.Radius * 0.6f))
        {
            actionType = (int)CommanderObsLayout.ActionType.Move;
            target = ScriptedCommander.BestCellToward(self.Hex, zone.Hex, runner);
            formation = HexCoord.Distance(self.Hex, zone.Hex) > 3
                ? (int)CommanderObsLayout.Formation.Column
                : (int)CommanderObsLayout.Formation.Square;
        }
        return true;
    }

    static void NewMatch()
    {
        _raiderId[0] = _raiderId[1] = -1;
        _planTick[0] = _planTick[1] = -1;
    }

    /// <summary>The side's raider this tick (−1 = none): sticky while it lives, re-chosen once per tick otherwise.</summary>
    static int RaiderOf(TeamType team, RLTickContext ctx, MatchRunner runner)
    {
        int t = (int)team;
        if (_planTick[t] == ctx.Tick) return _raiderId[t];
        _planTick[t] = ctx.Tick;

        if (ctx.ArmyCount[t] < MinArmies) { _raiderId[t] = -1; return -1; }
        RLTickContext.ArmySnap current = null, fastest = null;
        for (int i = 0; i < ctx.Armies.Count; i++)
        {
            RLTickContext.ArmySnap a = ctx.Armies[i];
            if (a.Team != team || a.Count <= 1) continue;
            if (a.Id == _raiderId[t]) current = a;
            if (ScriptedCommander.IsGarrison(a, ctx, runner, out _)) continue;
            if (fastest == null || a.Capabilities[0] > fastest.Capabilities[0] ||
                (Mathf.Approximately(a.Capabilities[0], fastest.Capabilities[0]) && a.Id < fastest.Id))
                fastest = a;
        }
        // Keep the raider while it lives (also when it has become a garrison: it holds what it took).
        _raiderId[t] = current != null ? current.Id : (fastest != null ? fastest.Id : -1);
        return _raiderId[t];
    }

    /// <summary>
    /// The zone to raid: enemy-owned with the fewest known enemy units inside (then nearest the raider); with no enemy
    /// zone, the zone nearest the enemy base that we do not own. False when there is nothing to raid.
    /// </summary>
    static bool PickTarget(RLTickContext.ArmySnap self, RLTickContext ctx, MatchRunner runner, out RLTickContext.ZoneSnap pick)
    {
        pick = default;
        TeamType team = self.Team, enemy = BattleScore.Enemy(team);
        float best = float.MaxValue;
        bool found = false;
        for (int i = 0; i < ctx.Zones.Count; i++)
        {
            RLTickContext.ZoneSnap z = ctx.Zones[i];
            if (!z.HasOwner || z.Owner != enemy) continue;
            float score = z.SpottedInside(enemy, team) * 10f + HexCoord.Distance(self.Hex, z.Hex);
            if (score < best) { best = score; pick = z; found = true; }
        }
        if (found) return true;

        HexCoord enemyBase = runner.Grid.WorldToHex(runner.Map.BaseOf(enemy));
        for (int i = 0; i < ctx.Zones.Count; i++)
        {
            RLTickContext.ZoneSnap z = ctx.Zones[i];
            if (z.HasOwner && z.Owner == team) continue;
            float score = HexCoord.Distance(enemyBase, z.Hex);
            if (score < best) { best = score; pick = z; found = true; }
        }
        return found;
    }

    static float PlanarSq(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return dx * dx + dz * dz;
    }
}
