using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// CommanderObsLayout — the single definition of what the commander policy SEES and what it can DO.
///
/// Every size, feature and action branch is declared here and nowhere else: the agent writes
/// observations in this order, the runner configures ML-Agents' BehaviorParameters and buffer sensors
/// from these constants, and the fingerprint hashes <see cref="Describe"/> into <c>obs_hash</c>. Change
/// anything here and the hash changes, so a resume against an old network is refused automatically
/// (RL-DESIGN §9) instead of silently feeding it misaligned inputs.
///
/// THE DESIGN RULES THIS FOLLOWS (RL-DESIGN §6):
///   • Relative, not absolute: every position is a hex offset (dq, dr) from the observing army. A new
///     map is a new distribution over the same features, not unfamiliar inputs.
///   • Capabilities, not identities: a unit type is seen as its stat vector (<see cref="WriteCapabilities"/>),
///     never a one-hot of UnitClass — a new unit type is a new point in a known space.
///   • Reserved padding: every entity vector ends in <see cref="Padding"/> zero slots, so a future
///     feature can be ADDED without changing the network's input width.
///   • Append-only enums: action types and formations only ever grow at the end.
///
/// OBSERVATIONS
///   Vector (fixed):  self army + global state + padding + a radius-<see cref="HexRadius"/> terrain window.
///                    The terrain window includes BUSH COVER per hex and the first padding slot says how much of
///                    the army is concealed right now — without them the policy cannot learn to hide or ambush
///                    (bushes hide units from spotting under fog of war, RL-DESIGN §3.3).
///   Buffer "Armies": up to <see cref="MaxArmies"/> other armies (friend and foe), attention-pooled. A
///                    FRIENDLY entry also carries that teammate's order in force (<see cref="ArmyOrderSlot"/>),
///                    the only channel through which per-army decisions can coordinate.
///   Buffer "Zones":  up to <see cref="MaxZones"/> capture zones.
/// ACTIONS (multi-discrete)
///   0 action type (Hold / Move / Attack / Retreat) · 1 target hex in the disc · 2 formation · 3 purchase.
/// </summary>
public static class CommanderObsLayout
{
    /// <summary>Bump when the MEANING of an existing slot changes without its size changing.
    /// v2 (04.10): relative hex offsets ÷ 32 instead of ÷ 16 (see <see cref="OffsetScale"/>); move_speed
    /// capability ÷ 20 instead of ÷ 10 (unit speeds doubled for the 1000 m map — same input band).</summary>
    public const int Version = 2;

    // ------------------------------------------------------------------ geometry

    /// <summary>Radius of the relative hex disc used for movement targets and the terrain window.</summary>
    public const int HexRadius = 4;
    /// <summary>Hexes in that disc: 3R(R+1)+1 = 61.</summary>
    public static readonly int DiscCells = 3 * HexRadius * (HexRadius + 1) + 1;
    /// <summary>
    /// Scale for relative hex offsets (dq, dr, distance) of armies, zones, bases and order targets.
    ///
    /// The trainer does NOT normalise observations (<c>normalize: false</c>), so this constant alone decides the
    /// size of those inputs. 16 was chosen for the 500 m level (~42 hexes corner to corner → at most ~2.6). The
    /// battlefield level is 1000 m (~70 hexes) and would have fed values up to ~4.5 — beyond anything the policy
    /// was trained on, and large enough to swamp the 0..1 features next to them. 32 keeps the widest offset on the
    /// current map near 2.2, the same band as before, and leaves room for a map up to ~1.2× larger again.
    /// </summary>
    public const float OffsetScale = 32f;

    // ------------------------------------------------------------------ actions (APPEND ONLY)

    public enum ActionType { Hold = 0, Move = 1, Attack = 2, Retreat = 3 }
    public const int ActionTypeCount = 4;
    public static readonly string[] ActionTypeKeys = { "hold", "move", "attack", "retreat" };

    public enum Formation { Line = 0, Column = 1, Square = 2, Deep = 3 }
    public const int FormationCount = 4;
    public static readonly string[] FormationKeys = { "line", "column", "square", "deep" };

    /// <summary>Purchase branch: 0 = buy nothing, 1..MaxCards = buy roster card (index − 1).</summary>
    public const int MaxCards = 4;
    public static int PurchaseBranchSize => MaxCards + 1;

    public static int[] BranchSizes => new[] { ActionTypeCount, DiscCells, FormationCount, PurchaseBranchSize };

    // ------------------------------------------------------------------ observation sizes

    public const int Padding = 8;
    public const int CapabilitySize = 8;

    public const int SelfSize = 1 + 1 + 1 + 1 + 1 + ActionTypeCount + FormationCount + CapabilitySize + 3 + 3;   // 27
    public const int GlobalSize = 13 + MaxCards + MaxCards;                                                     // 21
    /// <summary>First reserved vector slot: fraction of the army's own units concealed in a bush right now.</summary>
    public const int SelfConcealedSlot = SelfSize + GlobalSize;
    /// <summary>
    /// Reserved vector slots 2–3: own and enemy VICTORY POINTS ÷ target (<see cref="VictoryPoints"/>). The battle is
    /// a race to the target, so the policy must see how far each side is — with zones held (global block) it can
    /// tell how soon each bar fills and whether a recapture can still overturn the race. Public on the HUD, so
    /// exact under fog of war. Uses padding, so the input width is unchanged.
    /// </summary>
    public const int VictoryPointsSlot = SelfConcealedSlot + 1;
    /// <summary>walkable, height_delta, occupancy_balance, bush_cover.</summary>
    public const int TerrainFeaturesPerCell = 4;
    public static int TerrainSize => DiscCells * TerrainFeaturesPerCell;                                       // 244
    public static int VectorSize => SelfSize + GlobalSize + Padding + TerrainSize;                             // 300

    public const int MaxArmies = 16;
    /// <summary>Seconds that map an enemy army's "last seen" age to 1 (first reserved army slot).</summary>
    public const float SeenAgeScale = 30f;
    public const int ArmyFeatureSize = 8 + CapabilitySize + Padding;                                            // 24
    /// <summary>Army entity: first reserved slot (seen_age, enemies only).</summary>
    public const int ArmySeenAgeSlot = 8 + CapabilitySize;                                                      // 16
    /// <summary>
    /// Army entity, FRIENDLY entries only: the teammate's order in force — move / attack / retreat one-hot
    /// (all zero = no order yet), then its target as dq, dr, dist from the OBSERVER. Lets armies coordinate
    /// ("someone already goes for that zone") without any joint action. Enemy entries keep zeros (fog of war:
    /// nobody sees the enemy's orders). Occupies reserved slots 2–7, so the input width is unchanged.
    /// </summary>
    public const int ArmyOrderSlot = ArmySeenAgeSlot + 1;                                                       // 17..22
    public const int ArmyOrderSize = 3 + 3;
    public const int MaxZones = 8;
    public const int ZoneFeatureSize = 12 + Padding;                                                            // 20
    /// <summary>
    /// Zone entity, first reserved slot: 1 while the zone PAYS its owner this second (held, no enemy inside — see
    /// <see cref="VictoryPoints"/>, decision 11.10). For the policy's own flag it says "an intruder has stopped my
    /// points" even when the intruder is hidden — the same thing the HUD flag shows a player. Uses padding, so the
    /// input width is unchanged and a policy trained before the rule can be initialised from.
    /// </summary>
    public const int ZoneScoringSlot = 12;

    public const string ArmiesSensorName = "Armies";
    public const string ZonesSensorName = "Zones";

    // ------------------------------------------------------------------ the relative hex disc

    private static HexCoord[] _disc;
    private static Dictionary<HexCoord, int> _discIndex;

    /// <summary>Offsets of the disc in a fixed canonical order (dq ascending, then dr ascending).</summary>
    public static HexCoord[] Disc
    {
        get
        {
            if (_disc != null) return _disc;
            var list = new List<HexCoord>(DiscCells);
            for (int dq = -HexRadius; dq <= HexRadius; dq++)
            {
                int lo = Mathf.Max(-HexRadius, -dq - HexRadius);
                int hi = Mathf.Min(HexRadius, -dq + HexRadius);
                for (int dr = lo; dr <= hi; dr++) list.Add(new HexCoord(dq, dr));
            }
            _disc = list.ToArray();
            _discIndex = new Dictionary<HexCoord, int>(_disc.Length);
            for (int i = 0; i < _disc.Length; i++) _discIndex[_disc[i]] = i;
            return _disc;
        }
    }

    /// <summary>Index of the (0,0) offset — "stay here / re-form where you stand". Never masked.</summary>
    public static int SelfCellIndex => IndexOf(new HexCoord(0, 0));

    public static int IndexOf(HexCoord offset)
    {
        if (_discIndex == null) _ = Disc;
        return _discIndex.TryGetValue(offset, out int i) ? i : -1;
    }

    /// <summary>
    /// The disc cell that best points from <paramref name="from"/> toward <paramref name="to"/>: the
    /// target itself when it is inside the disc, otherwise the cell on the rim along the line to it.
    /// </summary>
    public static int IndexToward(HexCoord from, HexCoord to)
    {
        int dist = HexCoord.Distance(from, to);
        if (dist <= HexRadius) return IndexOf(new HexCoord(to.q - from.q, to.r - from.r));

        // Walk the line one hex at a time up to the rim — StepToward is the grid's own line rule.
        HexCoord cur = from;
        for (int i = 0; i < HexRadius; i++) cur = HexCoord.StepToward(cur, to);
        return IndexOf(new HexCoord(cur.q - from.q, cur.r - from.r));
    }

    // ------------------------------------------------------------------ capabilities

    /// <summary>
    /// A unit type as capabilities (RL-DESIGN §6 rule 2). Averaged over an army's members. Scales keep
    /// every entry roughly within 0..2.
    /// </summary>
    public static void WriteCapabilities(UnitController u, float[] into, int offset)
    {
        UnitType t = u.unitType;
        Health h = u.Health;
        float dps = t != null && t.attackPeriod > 0f ? t.attackStrength / t.attackPeriod : 0f;
        into[offset + 0] = (t != null ? t.moveSpeed : u.MoveSpeed) / 20f;   // ÷20 since speeds doubled (04.10)
        into[offset + 1] = u.AttackRange / 40f;
        into[offset + 2] = dps / 25f;
        into[offset + 3] = (h != null ? h.Max : 100f) / 250f;
        into[offset + 4] = (t != null ? t.defenseStrength : 0f) / 20f;
        into[offset + 5] = t != null && t.repelsCharge ? 1f : 0f;
        into[offset + 6] = t != null && t.ignoresInterceptors ? 1f : 0f;
        into[offset + 7] = u.BodyRadius / 2f;
    }

    // ------------------------------------------------------------------ description (→ obs_hash)

    /// <summary>
    /// Canonical text of the whole layout: version, every feature name in order, every size and branch.
    /// Hashed into obs_hash by the fingerprint (build time) and the runtime (logging) alike.
    /// </summary>
    public static string Describe()
    {
        var sb = new StringBuilder();
        sb.Append("commander_obs v").Append(Version).Append('\n');
        sb.Append("hex_radius=").Append(HexRadius).Append(" disc=").Append(DiscCells)
          .Append(" offsets/").Append(OffsetScale).Append('\n');
        sb.Append("self=").Append(SelfSize).Append(": count,health,in_combat,moving,ticks_since_order,last_action[")
          .Append(ActionTypeCount).Append("],last_formation[").Append(FormationCount).Append("],capabilities[")
          .Append(CapabilitySize).Append("],own_base(dq,dr,dist),enemy_base(dq,dr,dist)\n");
        sb.Append("global=").Append(GlobalSize).Append(": money,income,enemy_income,zones_mine,zones_enemy,zone_count,")
          .Append("army_value_share,unit_count_share,remaining_frac,remaining_s,elapsed_frac,my_armies,enemy_armies_known,")
          .Append("can_afford[").Append(MaxCards).Append("],producing[").Append(MaxCards).Append("]\n");
        sb.Append("padding=").Append(Padding).Append(": self_concealed_frac,victory_points_mine/target,victory_points_enemy/target,reserved[")
          .Append(Padding - 3).Append("]\n");
        sb.Append("win: victory points race (each held zone pays points per second; first to target wins)\n");
        sb.Append("terrain=").Append(TerrainSize).Append(": per disc cell walkable,height_delta,occupancy_balance(spotted enemies),bush_cover\n");
        sb.Append("capabilities: move_speed/20,attack_range/40,dps/25,max_health/250,defense/20,repels_charge,")
          .Append("ignores_interceptors,body_radius/2\n");
        sb.Append("armies buffer max=").Append(MaxArmies).Append(" size=").Append(ArmyFeatureSize)
          .Append(": is_enemy,dq,dr,dist,count,health,in_combat,moving,capabilities[").Append(CapabilitySize)
          .Append("],seen_age/").Append(SeenAgeScale)
          .Append(",friendly_order{move,attack,retreat},friendly_order_target(dq,dr,dist)")
          .Append(",padding[").Append(Padding - 1 - ArmyOrderSize).Append("]\n");
        sb.Append("zones buffer max=").Append(MaxZones).Append(" size=").Append(ZoneFeatureSize)
          .Append(": dq,dr,dist,radius_hex,owner_mine,owner_enemy,neutral,progress_mine,progress_enemy,")
          .Append("contested,friendly_inside,enemy_inside_spotted,padding[").Append(Padding).Append("]\n");
        sb.Append("fog_of_war: enemy armies (spotted + remembered), enemy occupancy and zone presence = what the own side has spotted\n");
        sb.Append("actions: type{").Append(string.Join(",", ActionTypeKeys)).Append("} target{disc ")
          .Append(DiscCells).Append("} formation{").Append(string.Join(",", FormationKeys)).Append("} purchase{none+")
          .Append(MaxCards).Append("}\n");
        return sb.ToString();
    }

    /// <summary>The input/output SHAPE only — two layouts with equal shape can share a network (§9.8).</summary>
    public static string ShapeKey()
        => $"vec{VectorSize}|armies{MaxArmies}x{ArmyFeatureSize}|zones{MaxZones}x{ZoneFeatureSize}|act{string.Join(",", BranchSizes)}";

    /// <summary>Columns for a formation shape given the army's head-count.</summary>
    public static int ColumnsFor(Formation f, int count)
    {
        count = Mathf.Max(1, count);
        switch (f)
        {
            case Formation.Line:   return Mathf.Clamp(Mathf.CeilToInt(count / 2f), 1, count);
            case Formation.Column: return Mathf.Min(3, count);
            case Formation.Deep:   return Mathf.Min(2, count);
            default:               return Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(count)));
        }
    }
}
