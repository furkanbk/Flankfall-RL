using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// ScriptedCommander — the hand-written commander, expressed in the POLICY'S OWN action space.
///
/// It plays three roles (RL-DESIGN §3.5, §9.7, spike friction #13):
///   • TEACHER — its decisions are recorded as ML-Agents demonstrations for behaviour cloning;
///   • FIXED OPPONENT — evaluation pits the policy against it, the one absolute skill curve (self-play
///     Elo against a moving pool of past selves means little early on);
///   • CANARY PLAYER — fixed-seed scripted matches whose statistics reveal when the game itself changed.
///
/// WHAT IT DOES. The FIGHT judgement is the in-game Utility AI's, unchanged (<see cref="UtilityScorer"/>):
/// attack when close and confident, retreat when outmatched, never yank an engaged army out of melee.
/// On top of that it plays the OBJECTIVE, which the in-game Utility AI does not: an army not needed in a
/// fight walks to the nearest zone its side does not securely hold, spreading armies over zones (each
/// army sent to a zone this tick makes that zone less attractive to the next). Without this layer the
/// teacher would demonstrate "never take a flag", the one behaviour the policy must unlearn.
///
/// GARRISONS (decision 11.10, <see cref="RLTrainingSettings.scriptedGarrisonHeldZones"/>). A held zone pays only while
/// no enemy unit stands in it, so a flag left empty is a flag any passing enemy switches off. While the side has
/// more than one army, the SMALLEST of its armies standing in each held zone stays there (<see cref="IsGarrison"/>):
/// it holds the centre, fights what enters or comes right up to the circle, retreats only when the Utility AI says it
/// is outmatched, and never chases. Every other army is free to take the next flag; a held flag with nobody of
/// ours inside counts as not secure again, so the nearest free army walks back to garrison it.
///
/// The purchase decision is made by the side's lowest-id army only. With <see cref="RLTrainingSettings.scriptedBalancedPurchases"/>
/// it saves up for the card whose unit type the side fields the fewest armies of, so reinforcements are a mix of every
/// card in the roster (archers included) instead of whichever card is cheapest.
///
/// STYLES. This is the RUSH style. A side whose <see cref="RLRuntimeConfig.StyleOf"/> is BaitAndFlank asks
/// <see cref="BaitAndFlankTeacher"/> first; it handles the flankers and hands the bait (and a lone army) back
/// to the rush logic below, so both styles share one fight judgement and one purchase rule. A Raider side asks
/// <see cref="RaiderTeacher"/> the same way: it steers its one raiding army and hands every other army back here.
///
/// ARCHERS (ranged armies, <see cref="UnitType.projectile"/>). The roster decides what the scripted side fields, so an
/// archer card is bought and deployed like any other. The only archer-specific rule is WHEN to engage
/// (<see cref="EngagementRange"/>): a ranged army judges the fight at its own reach, because its attack order shoots
/// from a standoff instead of closing to melee. Every other unit type keeps the melee-tuned range unchanged.
///
/// Every output is a valid action for the agent's masks (only walkable target hexes are chosen).
/// Pure decision-making: it issues no commands itself — the agent executes whatever this returns.
/// </summary>
public static class ScriptedCommander
{
    private static readonly List<AIArmy> _enemies = new List<AIArmy>(16);

    public static void Decide(CommanderAgent agent, RLTickContext.ArmySnap self, RLTickContext ctx, MatchRunner runner,
                              out int actionType, out int target, out int formation, out int purchase)
    {
        actionType = (int)CommanderObsLayout.ActionType.Hold;
        target = CommanderObsLayout.SelfCellIndex;
        formation = (int)CommanderObsLayout.Formation.Square;
        purchase = 0;
        if (self == null) return;

        TeamType team = self.Team;
        if (IsGarrison(self, ctx, runner, out RLTickContext.ZoneSnap post))
        {
            DecideGarrison(self, ctx, runner, post, out actionType, out target, out formation);
            purchase = PickPurchase(self, ctx, team, runner);
            return;
        }
        if (runner.Config.StyleOf(team) == ScriptedStyle.BaitAndFlank &&
            BaitAndFlankTeacher.Decide(self, ctx, runner, out actionType, out target, out formation))
        {
            purchase = PickPurchase(self, ctx, team, runner);
            return;
        }
        if (runner.Config.StyleOf(team) == ScriptedStyle.Raider &&
            RaiderTeacher.Decide(self, ctx, runner, out actionType, out target, out formation))
        {
            purchase = PickPurchase(self, ctx, team, runner);
            return;
        }

        // FOG OF WAR: the scripted opponent plays by the same rules as the policy — it only considers enemy
        // armies its side has in sight right now (the Utility scorer reads live army data, so remembered
        // armies are left out rather than leaking where they really are).
        _enemies.Clear();
        List<RLTickContext.ArmySnap> known = ctx.EnemyKnown[(int)team];
        for (int i = 0; i < known.Count; i++)
            if (!known[i].Remembered && known[i].Army != null) _enemies.Add(known[i].Army);

        UtilityScorer.Verdict v = UtilityScorer.Score(self.Army, _enemies, EngagementRange(self.Army, runner));
        RLTickContext.ArmySnap enemySnap = v.Target != null ? FindKnown(ctx, team, v.Target) : null;

        if (v.Action == AIActionType.Attack && enemySnap != null)
        {
            actionType = (int)CommanderObsLayout.ActionType.Attack;
            target = BestCellToward(self.Hex, enemySnap.Hex, runner);
            formation = (int)CommanderObsLayout.Formation.Line;
        }
        else if (self.InCombat)
        {
            // The Utility AI's rule: do not pull an engaged army out of melee unless attacking.
        }
        else if (v.Action == AIActionType.Retreat)
        {
            actionType = (int)CommanderObsLayout.ActionType.Retreat;
            formation = (int)CommanderObsLayout.Formation.Line;
        }
        else
        {
            RLTickContext.ZoneSnap? zone = PickZone(self, ctx, team,
                runner.Settings.scriptedGarrisonHeldZones && ctx.ArmyCount[(int)team] >= 2);
            bool enemyNear = v.Target != null && v.Proximity >= 0.6f;
            if (zone.HasValue && !enemyNear)
            {
                RLTickContext.ZoneSnap z = zone.Value;
                ctx.ZoneClaims[(int)team].TryGetValue(z.Zone, out int claims);
                ctx.ZoneClaims[(int)team][z.Zone] = claims + 1;

                float dx = self.Center.x - z.Center.x, dz = self.Center.z - z.Center.z;
                bool inside = dx * dx + dz * dz < (z.Radius * 0.6f) * (z.Radius * 0.6f);
                if (!inside)
                {
                    actionType = (int)CommanderObsLayout.ActionType.Move;
                    target = BestCellToward(self.Hex, z.Hex, runner);
                    formation = HexCoord.Distance(self.Hex, z.Hex) > 3
                        ? (int)CommanderObsLayout.Formation.Column
                        : (int)CommanderObsLayout.Formation.Square;
                }
                // inside: Hold — standing in the circle IS the capture.
            }
            else if (v.Action == AIActionType.Advance && enemySnap != null)
            {
                actionType = (int)CommanderObsLayout.ActionType.Move;
                target = BestCellToward(self.Hex, enemySnap.Hex, runner);
                formation = (int)CommanderObsLayout.Formation.Column;
            }
        }

        purchase = PickPurchase(self, ctx, team, runner);
    }

    /// <summary>
    /// Range at which the Utility AI's verdict starts to want a fight for this army. Melee and artillery armies use
    /// <see cref="RLTrainingSettings.scriptedEngagementRange"/> (55 m) as always. A RANGED army (archers: its type has a
    /// <see cref="UnitType.projectile"/>) uses at least its own reach: its attack order makes it stop and volley as soon
    /// as the enemy army's nearest man is in reach (<c>UnitController.HandleCombat</c>), so with the melee range it would
    /// hold fire until the enemy was already close enough to charge it. An army is one unit type (DSU links need the same type), so its
    /// first living unit speaks for all of it. One list read per decision, no allocation.
    /// </summary>
    public static float EngagementRange(AIArmy army, MatchRunner runner)
    {
        float range = runner.Settings.scriptedEngagementRange;
        UnitType type = army != null ? FirstUnitType(army) : null;
        return type != null && type.projectile != null ? Mathf.Max(range, type.attackRange) : range;
    }

    /// <summary>
    /// True when this army is the garrison of a zone its side holds: it stands inside the flag's circle and is the
    /// smallest of its side's armies there (ties → lower id), and the side has another army to do the capturing.
    /// Off when <see cref="RLTrainingSettings.scriptedGarrisonHeldZones"/> is off. Pure; a few zones × a few armies.
    /// </summary>
    public static bool IsGarrison(RLTickContext.ArmySnap self, RLTickContext ctx, MatchRunner runner, out RLTickContext.ZoneSnap post)
    {
        post = default;
        if (!runner.Settings.scriptedGarrisonHeldZones || ctx.ArmyCount[(int)self.Team] < 2) return false;
        for (int i = 0; i < ctx.Zones.Count; i++)
        {
            RLTickContext.ZoneSnap z = ctx.Zones[i];
            if (!z.HasOwner || z.Owner != self.Team || !IsSelfInside(self, z)) continue;
            for (int k = 0; k < ctx.Armies.Count; k++)
            {
                RLTickContext.ArmySnap a = ctx.Armies[k];
                if (a.Id == self.Id || a.Team != self.Team || !IsSelfInside(a, z)) continue;
                if (a.Count < self.Count || (a.Count == self.Count && a.Id < self.Id)) return false;   // a smaller one holds it
            }
            post = z;
            return true;
        }
        return false;
    }

    /// <summary>
    /// The garrison's orders: retreat when outmatched, attack a known enemy inside the circle or within two hexes of
    /// its edge, step back to the centre when pushed out of it, otherwise hold. It never chases beyond that.
    /// </summary>
    static void DecideGarrison(RLTickContext.ArmySnap self, RLTickContext ctx, MatchRunner runner, RLTickContext.ZoneSnap post,
                               out int actionType, out int target, out int formation)
    {
        actionType = (int)CommanderObsLayout.ActionType.Hold;
        target = CommanderObsLayout.SelfCellIndex;
        formation = (int)CommanderObsLayout.Formation.Square;
        if (self.InCombat) return;   // the Utility AI's rule: never yank an engaged army out of melee

        TeamType team = self.Team;
        _enemies.Clear();
        List<RLTickContext.ArmySnap> known = ctx.EnemyKnown[(int)team];
        for (int i = 0; i < known.Count; i++)
            if (!known[i].Remembered && known[i].Army != null) _enemies.Add(known[i].Army);
        UtilityScorer.Verdict v = UtilityScorer.Score(self.Army, _enemies, EngagementRange(self.Army, runner));
        if (v.Action == AIActionType.Retreat)
        {
            actionType = (int)CommanderObsLayout.ActionType.Retreat;
            formation = (int)CommanderObsLayout.Formation.Line;
            return;
        }

        // The nearest known enemy on (or right up to) the flag.
        float reach = post.Radius + 2f * runner.Grid.GameplayHexSize;
        RLTickContext.ArmySnap intruder = null;
        float best = reach * reach;
        for (int i = 0; i < known.Count; i++)
        {
            if (known[i].Remembered) continue;
            float dx = known[i].Center.x - post.Center.x, dz = known[i].Center.z - post.Center.z;
            float sq = dx * dx + dz * dz;
            if (sq <= best) { best = sq; intruder = known[i]; }
        }
        if (intruder != null)
        {
            actionType = (int)CommanderObsLayout.ActionType.Attack;
            target = BestCellToward(self.Hex, intruder.Hex, runner);
            formation = (int)CommanderObsLayout.Formation.Line;
            return;
        }

        float sx = self.Center.x - post.Center.x, sz = self.Center.z - post.Center.z;
        if (sx * sx + sz * sz > (post.Radius * 0.6f) * (post.Radius * 0.6f))
        {
            actionType = (int)CommanderObsLayout.ActionType.Move;
            target = BestCellToward(self.Hex, post.Hex, runner);
        }
    }

    /// <summary>
    /// The zone this army should go to: one its side does not securely hold (unowned, enemy-owned, or
    /// owned but under attack — and, with garrisons on, owned with nobody of ours inside), nearest first,
    /// with already-claimed zones made less attractive.
    /// </summary>
    static RLTickContext.ZoneSnap? PickZone(RLTickContext.ArmySnap self, RLTickContext ctx, TeamType team, bool garrisons)
    {
        TeamType enemy = BattleScore.Enemy(team);
        float best = float.MaxValue;
        RLTickContext.ZoneSnap? pick = null;
        for (int i = 0; i < ctx.Zones.Count; i++)
        {
            RLTickContext.ZoneSnap z = ctx.Zones[i];
            bool mine = z.HasOwner && z.Owner == team;
            bool threatened = z.SpottedInside(enemy, team) > 0 || (z.HasProgress && z.ProgressTeam == enemy);
            bool heldByUs = z.Inside(team) > 0;
            if (mine && !threatened && (!garrisons || heldByUs)) continue;   // secure (and garrisoned, when garrisons are on)
            if (!mine && heldByUs && !threatened && !IsSelfInside(self, z)) continue;   // someone of ours is already taking it

            ctx.ZoneClaims[(int)team].TryGetValue(z.Zone, out int claims);
            float score = HexCoord.Distance(self.Hex, z.Hex) + claims * 6f;
            if (score < best) { best = score; pick = z; }
        }
        return pick;
    }

    static bool IsSelfInside(RLTickContext.ArmySnap self, RLTickContext.ZoneSnap z)
    {
        float dx = self.Center.x - z.Center.x, dz = self.Center.z - z.Center.z;
        return dx * dx + dz * dz < z.Radius * z.Radius;
    }

    static readonly int[] _armiesOfCard = new int[CommanderObsLayout.MaxCards];

    /// <summary>
    /// The card to buy this tick (1..MaxCards), or 0. Only the side's lowest-id army buys, so a side buys at most one
    /// card per tick.
    ///
    /// BALANCED (<see cref="RLTrainingSettings.scriptedBalancedPurchases"/>, default): count the side's armies per card
    /// (an army is one unit type, so its first unit's type names its card) and pick the card with the fewest; if it is
    /// not affordable yet, buy nothing and let the coins accumulate. Stateless — a side that lost its archers wants
    /// archers again — and a few armies × MaxCards comparisons per tick, no allocation.
    /// OLD (switch off): cycle from ArmyCount % cards to the first affordable card, which in practice is always the
    /// cheapest one.
    /// </summary>
    static int PickPurchase(RLTickContext.ArmySnap self, RLTickContext ctx, TeamType team, MatchRunner runner)
    {
        if (!ctx.IsBuyer(self)) return 0;

        BattleEconomy eco = BattleEconomy.Instance;
        if (eco == null || eco.Roster == null || eco.Roster.cards.Count == 0) return 0;
        int cards = Mathf.Min(eco.Roster.cards.Count, CommanderObsLayout.MaxCards);

        // BALANCE EXPERIMENT (duel --red-buy/--blue-buy artillery): this side buys only artillery, saving up for it.
        if (runner.Config.ArtilleryOnlyBuy[(int)team])
        {
            for (int c = 0; c < cards; c++)
            {
                ArmyCardDefinition def = eco.Card(c);
                if (def != null && def.unitType != null && def.unitType.unitClass == UnitClass.Artillery)
                    return eco.CanPurchase(team, c) ? c + 1 : 0;
            }
            return 0;
        }

        if (!runner.Settings.scriptedBalancedPurchases)
        {
            int start = ctx.ArmyCount[(int)team] % cards;   // cycle through the roster as the army grows
            for (int k = 0; k < cards; k++)
            {
                int c = (start + k) % cards;
                if (eco.CanPurchase(team, c)) return c + 1;
            }
            return 0;
        }

        for (int c = 0; c < cards; c++) _armiesOfCard[c] = 0;
        for (int i = 0; i < ctx.Armies.Count; i++)
        {
            RLTickContext.ArmySnap a = ctx.Armies[i];
            if (a.Team != team || a.Army == null) continue;
            UnitType type = FirstUnitType(a.Army);
            if (type == null) continue;
            for (int c = 0; c < cards; c++)
            {
                ArmyCardDefinition def = eco.Card(c);
                if (def != null && def.unitType == type) { _armiesOfCard[c]++; break; }
            }
        }

        int pick = -1, fewest = int.MaxValue;
        for (int c = 0; c < cards; c++)
        {
            ArmyCardDefinition def = eco.Card(c);
            if (def == null || def.cost <= 0) continue;
            if (_armiesOfCard[c] < fewest) { fewest = _armiesOfCard[c]; pick = c; }
        }
        return pick >= 0 && eco.CanPurchase(team, pick) ? pick + 1 : 0;   // not affordable yet: save for it
    }

    static UnitType FirstUnitType(AIArmy army)
    {
        List<UnitController> units = army.Units;
        for (int i = 0; i < units.Count; i++)
            if (units[i] != null) return units[i].unitType;
        return null;
    }

    /// <summary>
    /// The walkable disc cell that gets closest to <paramref name="goal"/> (ties → the nearer cell).
    /// Never returns a masked cell, so the scripted side is always a legal demonstrator.
    /// </summary>
    public static int BestCellToward(HexCoord from, HexCoord goal, MatchRunner runner)
    {
        HexCoord[] disc = CommanderObsLayout.Disc;
        int best = CommanderObsLayout.SelfCellIndex;
        int bestGoal = HexCoord.Distance(from, goal);
        int bestStep = 0;
        for (int d = 0; d < disc.Length; d++)
        {
            var abs = new HexCoord(from.q + disc[d].q, from.r + disc[d].r);
            if (!runner.Grid.Contains(abs) || !runner.Map.Walkable(abs)) continue;
            int toGoal = HexCoord.Distance(abs, goal);
            int step = HexCoord.Distance(from, abs);
            if (toGoal < bestGoal || (toGoal == bestGoal && step < bestStep))
            {
                best = d; bestGoal = toGoal; bestStep = step;
            }
        }
        return best;
    }

    static RLTickContext.ArmySnap FindKnown(RLTickContext ctx, TeamType observer, AIArmy army)
    {
        List<RLTickContext.ArmySnap> known = ctx.EnemyKnown[(int)observer];
        for (int i = 0; i < known.Count; i++) if (known[i].Army == army) return known[i];
        return null;
    }

    static RLTickContext.ArmySnap Find(RLTickContext ctx, AIArmy army)
    {
        for (int i = 0; i < ctx.Armies.Count; i++) if (ctx.Armies[i].Army == army) return ctx.Armies[i];
        return null;
    }
}
