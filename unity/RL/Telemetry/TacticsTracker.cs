using System.Text;
using UnityEngine;

/// <summary>
/// TacticsTracker — counts, per side and per match, the TACTICS a commander actually uses: hiding in bushes,
/// blocking a zone unseen, attacking out of cover, flanking, pincers and piling armies onto one zone. Written
/// into the match_end event as "tactics" (→ match_outcome.final_state in the DB) and summarised by
/// `rl evaluate` for the policy next to the scripted commander. Measurement only: nothing here feeds the
/// observation or the reward (RL-DESIGN §7 — reward the outcome, never a behaviour).
///
/// WHAT EACH COUNTER MEANS (both sides, always):
///   army_s / concealed_army_s   army-seconds alive / of them, the share of members inside a bush
///                               (ArmySnap.Concealed summed per tick) → "how much of the time it hides".
///   hidden_block_s              zone-seconds where this side has units inside a zone the enemy also stands
///                               in (capture frozen) and the enemy has spotted NONE of them — a hidden block.
///   attack_orders / ambush_attacks   new attack orders / of them, issued by an army at least
///                               <see cref="AmbushConcealedFraction"/> concealed — attacking out of cover.
///   flanks / surrounds          FLANKED / SURROUNDED shocks this side INFLICTED on enemy armies.
///   pincers                     of those shock events, the ones caused by two or more attacking armies —
///                               coordinated play (bait-and-flank), not one army walking round the back.
///   pileup_sum / pileup_samples mean number of own armies inside the same zone, over (tick, zone) pairs with
///                               at least one there — 1.0 = armies spread out, higher = they converge. Written as
///                               sum and count so matches aggregate exactly.
///
/// Cost: one pass over the tick's armies and zones (a handful each) once per decision tick, plus a counter
/// bump per attack order / shock event. No allocation after construction. Nothing is networked.
/// </summary>
public sealed class TacticsTracker
{
    /// <summary>An attack counts as an ambush when at least this share of the attacking army is concealed.</summary>
    public const float AmbushConcealedFraction = 0.5f;

    private struct Side
    {
        public float ArmySeconds, ConcealedArmySeconds, HiddenBlockSeconds, PileupSum;
        public int AttackOrders, AmbushAttacks, Flanks, Surrounds, Pincers, PileupSamples;
    }

    private readonly Side[] _s = new Side[2];

    public void Reset()
    {
        _s[0] = default;
        _s[1] = default;
    }

    /// <summary>Account one decision tick lasting <paramref name="seconds"/> of game time.</summary>
    public void Tick(RLTickContext ctx, float seconds)
    {
        for (int a = 0; a < ctx.Armies.Count; a++)
        {
            RLTickContext.ArmySnap s = ctx.Armies[a];
            int t = (int)s.Team;
            _s[t].ArmySeconds += seconds;
            _s[t].ConcealedArmySeconds += s.Concealed * seconds;
        }

        for (int z = 0; z < ctx.Zones.Count; z++)
        {
            RLTickContext.ZoneSnap zone = ctx.Zones[z];
            for (int t = 0; t < 2; t++)
            {
                TeamType team = (TeamType)t, enemy = BattleScore.Enemy(team);
                if (zone.Inside(team) > 0 && zone.Inside(enemy) > 0 && zone.SpottedInside(team, enemy) == 0)
                    _s[t].HiddenBlockSeconds += seconds;

                int inside = 0;
                float r2 = zone.Radius * zone.Radius;
                for (int a = 0; a < ctx.Armies.Count; a++)
                {
                    RLTickContext.ArmySnap s = ctx.Armies[a];
                    if (s.Team != team) continue;
                    float dx = s.Center.x - zone.Center.x, dz = s.Center.z - zone.Center.z;
                    if (dx * dx + dz * dz <= r2) inside++;
                }
                if (inside > 0) { _s[t].PileupSamples++; _s[t].PileupSum += inside; }
            }
        }
    }

    /// <summary>A NEW attack order was issued by an army of <paramref name="team"/> with that share concealed.</summary>
    public void OnAttackOrder(TeamType team, float concealed)
    {
        _s[(int)team].AttackOrders++;
        if (concealed >= AmbushConcealedFraction) _s[(int)team].AmbushAttacks++;
    }

    /// <summary>An army of <paramref name="victim"/> was shocked by <paramref name="attackers"/> attacking armies.</summary>
    public void OnArmyShocked(TeamType victim, ShockKind kind, int attackers)
    {
        int by = (int)BattleScore.Enemy(victim);
        if (kind == ShockKind.Flanked) _s[by].Flanks++;
        else if (kind == ShockKind.Surrounded) _s[by].Surrounds++;
        else return;
        if (attackers >= 2) _s[by].Pincers++;
    }

    /// <summary>"tactics":{"red":{…},"blue":{…}} — appended to match_end.</summary>
    public void WriteJson(StringBuilder sb)
    {
        JsonText.Key(sb, "tactics").Append('{');
        WriteSide(sb, TeamType.Red); sb.Append(',');
        WriteSide(sb, TeamType.Blue);
        sb.Append('}');
    }

    void WriteSide(StringBuilder sb, TeamType team)
    {
        Side s = _s[(int)team];
        JsonText.Key(sb, JsonText.TeamKey(team)).Append('{');
        JsonText.KV(sb, "army_s", Mathf.Round(s.ArmySeconds)).Append(',');
        JsonText.KV(sb, "concealed_army_s", Mathf.Round(s.ConcealedArmySeconds * 10f) / 10f).Append(',');
        JsonText.KV(sb, "hidden_block_s", Mathf.Round(s.HiddenBlockSeconds)).Append(',');
        JsonText.KV(sb, "attack_orders", s.AttackOrders).Append(',');
        JsonText.KV(sb, "ambush_attacks", s.AmbushAttacks).Append(',');
        JsonText.KV(sb, "flanks", s.Flanks).Append(',');
        JsonText.KV(sb, "surrounds", s.Surrounds).Append(',');
        JsonText.KV(sb, "pincers", s.Pincers).Append(',');
        JsonText.KV(sb, "pileup_samples", s.PileupSamples).Append(',');
        JsonText.KV(sb, "pileup_sum", Mathf.Round(s.PileupSum));
        sb.Append('}');
    }
}
