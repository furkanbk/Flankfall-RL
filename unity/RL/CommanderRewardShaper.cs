using UnityEngine;

/// <summary>
/// CommanderRewardShaper — the reward, exactly as RL-DESIGN §7 specifies it:
///
///     R_T  = +1 win | −1 loss | 0 draw                       (terminal, zero-sum — the only truth)
///            ±timeoutTiebreakReward (0.2) when the time-limit tiebreak was decided on ARMY VALUE or DAMAGE (zones and
///            capture progress at the clock still pay ±1) — see
///            RLTrainingSettings.timeoutTiebreakReward: a full ±1 there rewarded passivity (decision 28.09)
///     r_t  = γ·Φ(s_{t+1}) − Φ(s_t)                           (potential-based shaping, every decision)
///     Φ(s) = w_z·Z(s) + w_a·A(s) + w_e·E(s) + w_p·P(s) + w_r·R(s)
///     Z(s) = (zones_mine − zones_enemy)/N + κ·(partial_mine − partial_enemy)/N
///            zones = the zones PAYING each side (held, no enemy inside) when
///            RLTrainingSettings.zoneTermCountsPayingZones is on (decision 11.10), else the zones owned. Paying
///            zones make contesting an enemy flag raise Φ the moment troops step onto it, make a retake worth
///            twice a neutral capture, and make an intruder on your own flag cost you — all as STATES.
///     A(s) = (armyValue_mine − armyValue_enemy)/(sum)        E(s) = same for income
///     P(s) = (victoryPoints_mine − victoryPoints_enemy)/target — the lead in the race that ends the battle
///            (each held zone pays points per second; first to the target wins). Z says how fast the lead
///            grows, P how much of it is banked — so retaking zones from a side that is ahead still pays.
///     R(s) = the PROJECTED race (decision 14.10, <see cref="RaceMargin"/>): play the race forward at today's paying
///            rates until one side reaches the target or the clock runs out, and take the points margin at that
///            moment as a share of the target (−1..1). Z and P are linear and separate, so being 50 behind cost the same
///            whether the enemy scored 1 or 3 points per second; R joins the two. It is constant while the rates stay
///            the same and jumps when they change, so a second enemy zone or a switched-off enemy flag is felt at
///            once, on any layout. With no zone paying R = P; it is meant to replace P (w_p = 0 when w_r is on).
///
/// WHY THIS CANNOT BE FARMED (§7.3). Shaping is a difference of POTENTIALS, i.e. of states, never a
/// payment for an event. Around any cycle (capture a flag, abandon it, recapture) the terms telescope
/// to ≤ 0, so looping is strictly unprofitable, and by Ng, Harada & Russell (1999) the optimal policy is
/// the same as with the terminal reward alone. Shaping only makes the path to it easier to find.
///
/// THE GOTCHA THAT BREAKS THE THEOREM (§7.4): Φ(terminal) ≡ 0. The final transition therefore pays
/// −Φ(s_last) (<see cref="Terminal"/>), so over a whole match the shaping sums to −Φ(s_0) — a constant —
/// and contributes nothing to the objective.
///
/// ZERO-SUM BY CONSTRUCTION: every term is antisymmetric, so Φ_blue = −Φ_red and Blue's reward is
/// exactly minus Red's. Computed once per decision tick from Red's point of view.
///
/// γ must equal the trainer's gamma (the launcher checks the YAML against the settings asset).
/// </summary>
public sealed class CommanderRewardShaper
{
    private readonly RLTrainingSettings _s;
    private float _lastPhiRed;
    private bool _started;

    /// <summary>Σ reward paid to Red this match (Blue's is the negative) — logged per match.</summary>
    public float CumulativeRed { get; private set; }
    public float LastPhiRed => _lastPhiRed;

    public CommanderRewardShaper(RLTrainingSettings settings) { _s = settings; }

    /// <summary>Φ from Red's point of view, read from the live battle. Blue's is the negative.</summary>
    public float PhiRed()
    {
        float phi = Phi(_s.wZones, _s.wArmy, _s.wEconomy, _s.kappa, CaptureZoneRegistry.Count,
                        ZoneTerm(TeamType.Red), ZoneTerm(TeamType.Blue),
                        BattleScore.PartialProgress(TeamType.Red), BattleScore.PartialProgress(TeamType.Blue),
                        BattleScore.ArmyValue(TeamType.Red), BattleScore.ArmyValue(TeamType.Blue),
                        BattleScore.Income(TeamType.Red), BattleScore.Income(TeamType.Blue),
                        _s.wPoints, VictoryPoints.Of(TeamType.Red), VictoryPoints.Of(TeamType.Blue), VictoryPoints.Target);
        if (_s.wRace != 0f)
        {
            // The rate is the RULE's rate (points per second from the zones paying now), so R predicts the real race.
            MatchTimer timer = MatchTimer.Instance;
            phi += _s.wRace * RaceMargin(VictoryPoints.Of(TeamType.Red), VictoryPoints.Of(TeamType.Blue),
                                         VictoryPoints.PerZonePerSecond * VictoryPoints.PayingZones(TeamType.Red),
                                         VictoryPoints.PerZonePerSecond * VictoryPoints.PayingZones(TeamType.Blue),
                                         VictoryPoints.Target, timer != null ? timer.SecondsRemaining : 0f);
        }
        return phi;
    }

    /// <summary>The zone count Z(s) uses for this side: paying zones (11.10) or owned zones (before).</summary>
    int ZoneTerm(TeamType team)
        => _s.zoneTermCountsPayingZones ? BattleScore.ZonesPaying(team) : BattleScore.ZonesHeld(team);

    // ------------------------------------------------------------------ the formula, pure (unit-tested)

    /// <summary>
    /// Φ for the side whose values come first ("mine"), as a pure function of the battle state. The
    /// live shaper and the reward-exploit tests (RL-DESIGN §7.7) both call this, so the tests exercise
    /// the real reward, not a copy of it. Swapping mine/theirs negates the result (antisymmetry).
    /// </summary>
    public static float Phi(float wZones, float wArmy, float wEconomy, float kappa, int zoneCount,
                            int zonesMine, int zonesTheirs, float partialMine, float partialTheirs,
                            float armyMine, float armyTheirs, float incomeMine, float incomeTheirs,
                            float wPoints = 0f, float pointsMine = 0f, float pointsTheirs = 0f, float pointsTarget = 100f)
    {
        int n = Mathf.Max(1, zoneCount);
        float z = (zonesMine - zonesTheirs) / (float)n + kappa * (partialMine - partialTheirs) / n;
        float a = BattleScore.Share(armyMine, armyTheirs);
        float e = BattleScore.Share(incomeMine, incomeTheirs);
        // The victory-points lead as a share of the target (−1..1): how far ahead in the race that ends the battle.
        float p = (pointsMine - pointsTheirs) / Mathf.Max(1f, pointsTarget);
        return wZones * z + wArmy * a + wEconomy * e + wPoints * p;
    }

    /// <summary>
    /// R(s), the projected race margin for "mine", in −1..1: advance both scores at their current rates (points per
    /// second) until the first side reaches <paramref name="target"/> or <paramref name="secondsLeft"/> runs out, and
    /// return (mine − theirs) / target at that moment. Antisymmetric (swap the sides → −R), bounded (each projected
    /// score is capped at the target), constant while the rates are constant (the race only "moves" when a zone starts
    /// or stops paying). Pure, unit-tested.
    /// </summary>
    public static float RaceMargin(float pointsMine, float pointsTheirs, float rateMine, float rateTheirs,
                                   float target, float secondsLeft)
    {
        target = Mathf.Max(1f, target);
        float horizon = Mathf.Max(0f, secondsLeft);
        float tMine = rateMine > 0f ? Mathf.Max(0f, target - pointsMine) / rateMine : float.PositiveInfinity;
        float tTheirs = rateTheirs > 0f ? Mathf.Max(0f, target - pointsTheirs) / rateTheirs : float.PositiveInfinity;
        float end = Mathf.Min(horizon, Mathf.Min(tMine, tTheirs));
        float mine = Mathf.Min(target, pointsMine + Mathf.Max(0f, rateMine) * end);
        float theirs = Mathf.Min(target, pointsTheirs + Mathf.Max(0f, rateTheirs) * end);
        return Mathf.Clamp((mine - theirs) / target, -1f, 1f);
    }

    /// <summary>
    /// The reward sequence a whole episode pays, given Φ at every decision tick (φ[0] = start) and the
    /// terminal outcome: γφ[k] − φ[k−1] per tick, then outcome − φ[last] (Φ(terminal) = 0). Exactly
    /// what <see cref="Begin"/>/<see cref="Tick"/>/<see cref="Terminal"/> pay, without a battle.
    /// </summary>
    public static float[] EpisodeRewards(float gamma, float[] phi, float outcome)
    {
        var r = new float[phi.Length];
        for (int k = 1; k < phi.Length; k++) r[k - 1] = gamma * phi[k] - phi[k - 1];
        r[phi.Length - 1] = outcome - phi[phi.Length - 1];
        return r;
    }

    /// <summary>Σ γ^k · r[k] — the discounted return the trainer optimises.</summary>
    public static double DiscountedReturn(float gamma, float[] rewards)
    {
        double g = 0, d = 1;
        for (int k = 0; k < rewards.Length; k++) { g += d * rewards[k]; d *= gamma; }
        return g;
    }

    /// <summary>Call once, after the armies are on the field: records Φ(s_0), pays nothing.</summary>
    public void Begin()
    {
        _lastPhiRed = PhiRed();
        _started = true;
        CumulativeRed = 0f;
    }

    /// <summary>The shaping reward for Red for the transition since the previous tick.</summary>
    public float Tick()
    {
        float phi = PhiRed();
        float r = _started ? _s.gamma * phi - _lastPhiRed : 0f;
        _lastPhiRed = phi;
        _started = true;
        CumulativeRed += r;
        return r;
    }

    /// <summary>
    /// The final reward for Red: the terminal outcome plus the closing shaping term −Φ(s_last)
    /// (Φ(terminal) = 0).
    ///
    /// An ABORTED match pays NOTHING: it did not reach a terminal state, it was cut off, and the runner
    /// reports it to ML-Agents as interrupted — the trainer then bootstraps from the critic's estimate
    /// of s_last. Paying −Φ(s_last) there would pretend s_last was terminal and bias the value.
    /// </summary>
    public float Terminal(BattleResult result, bool aborted)
    {
        if (aborted)
        {
            _started = false;
            return 0f;
        }
        float outcome = result.IsDraw ? 0f : (result.Winner == TeamType.Red ? 1f : -1f);
        // Out-lasting the clock is not winning: a time-limit tiebreak pays a fraction of a real win. Still zero-sum
        // (Blue gets the negative) and the shaping still telescopes, so Φ's policy invariance is untouched.
        // Only the NON-territorial rungs are scaled: holding more zones (rung 1) or more capture progress at the clock is
        // the zone play we want and still pays ±1; out-lasting it on army value / damage dealt pays a fraction.
        if (!result.IsDraw && result.Reason == BattleWinReason.TimeExpired &&
            (result.Tiebreak == BattleTiebreak.ArmyValue || result.Tiebreak == BattleTiebreak.DamageDealt))
            outcome *= _s.timeoutTiebreakReward;
        float r = outcome - _lastPhiRed;
        _lastPhiRed = 0f;
        _started = false;
        CumulativeRed += r;
        return r;
    }
}
