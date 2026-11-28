using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Reward-exploit tests — RL-DESIGN §7.7: validate the reward BEFORE spending GPU-days on it.
///
/// They run the live reward code (<see cref="CommanderRewardShaper.Phi"/> and
/// <see cref="CommanderRewardShaper.EpisodeRewards"/> are what the runner pays) on scripted state
/// sequences — a zone CYCLER (capture, lose, recapture …), a HOLDER (capture once, keep it), a TURTLE
/// (never leaves base), and random paths.
///
/// WHAT POTENTIAL-BASED SHAPING ACTUALLY GUARANTEES (the precise statement these tests pin down):
/// the DISCOUNTED return of any episode is exactly  γ^T · outcome − Φ(s₀)  — every shaping term
/// telescopes away. So no sequence of states (cycling, farming, turtling) can earn more than another
/// with the same outcome at the same time; only WINNING, and winning SOONER, pays. Shaping changes how
/// fast credit reaches the right decisions, never what is optimal.
/// Consequence for the turtle: it is not the shaping that beats it, it is the TERMINAL reward — the
/// time-limit rules hand the win to the side holding zones (tested below).
/// </summary>
public class RewardShapingTests
{
    const float Gamma = 0.999f;
    const float Wz = 0.4f, Wa = 0.25f, We = 0.03f, Kappa = 0.15f;
    const int Zones = 3;
    const int Ticks = 300;             // a 5-minute match at one decision per second
    const float BaseIncome = 0.2f, ZoneIncome = 0.2f;

    // Φ for "mine" given zone state; armies equal (share 0), income follows zones held.
    static float PhiZones(int mine, int theirs, float partialMine, float partialTheirs)
        => CommanderRewardShaper.Phi(Wz, Wa, We, Kappa, Zones, mine, theirs, partialMine, partialTheirs,
                                     100f, 100f, BaseIncome + ZoneIncome * mine, BaseIncome + ZoneIncome * theirs);

    /// <summary>Holder: fills a bar over 15 ticks from tick 10, then owns the zone to the end.</summary>
    static float[] HolderPath()
    {
        var phi = new float[Ticks + 1];
        for (int t = 0; t <= Ticks; t++)
        {
            if (t < 10) phi[t] = PhiZones(0, 0, 0f, 0f);
            else if (t < 25) phi[t] = PhiZones(0, 0, (t - 10) / 15f, 0f);
            else phi[t] = PhiZones(1, 0, 0f, 0f);
        }
        return phi;
    }

    /// <summary>Cycler: fill 15 ticks, own 1 tick, lose it, fill again … — the capture-event farmer.</summary>
    static float[] CyclerPath(out int captures)
    {
        var phi = new float[Ticks + 1];
        captures = 0;
        int phase = 0;
        for (int t = 0; t <= Ticks; t++)
        {
            if (t < 10) { phi[t] = PhiZones(0, 0, 0f, 0f); continue; }
            if (phase < 15) phi[t] = PhiZones(0, 0, phase / 15f, 0f);
            else { phi[t] = PhiZones(1, 0, 0f, 0f); captures++; }
            phase = phase == 15 ? 0 : phase + 1;   // owned for one tick, then lost
        }
        return phi;
    }

    static double Return(float[] phi, float outcome)
        => CommanderRewardShaper.DiscountedReturn(Gamma, CommanderRewardShaper.EpisodeRewards(Gamma, phi, outcome));

    // ------------------------------------------------------------------ the theorem

    [Test]
    public void DiscountedReturn_IsPathIndependent_ForRandomPaths()
    {
        var rng = new System.Random(7);
        for (int trial = 0; trial < 200; trial++)
        {
            int len = 20 + rng.Next(400);
            var phi = new float[len];
            for (int k = 0; k < len; k++) phi[k] = (float)(rng.NextDouble() * 1.8 - 0.9);
            float outcome = rng.Next(3) - 1;
            double expected = System.Math.Pow(Gamma, len - 1) * outcome - phi[0];
            Assert.AreEqual(expected, Return(phi, outcome), 1e-4, $"trial {trial}");
        }
    }

    [Test]
    public void Cycler_GainsNothing_OverHolder()
    {
        float[] holder = HolderPath();
        float[] cycler = CyclerPath(out int captures);
        Assert.Greater(captures, 10, "the cycler really cycles");
        foreach (float outcome in new[] { -1f, 0f, 1f })
            Assert.LessOrEqual(Return(cycler, outcome), Return(holder, outcome) + 1e-5, $"outcome {outcome}");
    }

    [Test]
    public void NaiveCaptureEventReward_WouldBeFarmed()
    {
        // Documents WHY the reward is potential-based (§7.3): paying for the capture EVENT makes cycling win.
        CyclerPath(out int cycles);
        const float perCapture = 0.1f;
        float naiveCycler = cycles * perCapture;
        float naiveHolder = 1 * perCapture;
        Assert.Greater(naiveCycler, naiveHolder);
    }

    [Test]
    public void Turtle_LosesToZoneTaker_ThroughTheTerminal()
    {
        // At the time limit the side holding more zones wins (BattleOutcome cascade, rung 1).
        float[] taker = HolderPath();
        var turtle = new float[Ticks + 1];
        for (int t = 0; t <= Ticks; t++) turtle[t] = -taker[t];     // zero-sum: the turtle's view of the same match
        double takerReturn = Return(taker, +1f);
        double turtleReturn = Return(turtle, -1f);
        Assert.Greater(takerReturn, 0.5);
        Assert.Less(turtleReturn, -0.5);
        Assert.AreEqual(-takerReturn, turtleReturn, 1e-4, "zero-sum");
    }

    [Test]
    public void WinningSooner_IsWorthMore()
    {
        var early = new float[101];
        var late = new float[Ticks + 1];
        Assert.Greater(Return(early, 1f), Return(late, 1f), "γ < 1 is the urgency term (§7.5)");
    }

    // ------------------------------------------------------------------ properties of Φ

    [Test]
    public void Phi_IsAntisymmetric()
    {
        var rng = new System.Random(11);
        for (int i = 0; i < 500; i++)
        {
            int zm = rng.Next(4), zt = rng.Next(4 - zm);
            float pm = (float)rng.NextDouble(), pt = (float)rng.NextDouble();
            float am = (float)rng.NextDouble() * 300f, at = (float)rng.NextDouble() * 300f;
            float im = (float)rng.NextDouble(), it = (float)rng.NextDouble();
            int vm = rng.Next(101), vt = rng.Next(101);   // victory points
            float mine = CommanderRewardShaper.Phi(Wz, Wa, We, Kappa, 3, zm, zt, pm, pt, am, at, im, it, 0.2f, vm, vt, 100f);
            float theirs = CommanderRewardShaper.Phi(Wz, Wa, We, Kappa, 3, zt, zm, pt, pm, at, am, it, im, 0.2f, vt, vm, 100f);
            Assert.AreEqual(-mine, theirs, 1e-5f);
        }
    }

    [Test]
    public void Terminal_ClosesThePotential()
    {
        // Φ(terminal) = 0 (§7.4): with γ = 1 the whole episode telescopes to outcome − Φ(s₀).
        var phi = new[] { 0.2f, 0.4f, -0.1f, 0.6f };
        float[] r = CommanderRewardShaper.EpisodeRewards(1f, phi, 1f);
        Assert.AreEqual(1f - phi[phi.Length - 1], r[r.Length - 1], 1e-6f);
        float sum = 0f;
        foreach (float x in r) sum += x;
        Assert.AreEqual(1f - phi[0], sum, 1e-5f);
    }

    [Test]
    public void ShapingCanNeverOutweighTheOutcome_WithTheShippedWeights()
    {
        var s = AssetDatabase.LoadAssetAtPath<RLTrainingSettings>("Assets/Data/RL/RLTrainingSettings.asset");
        Assert.IsNotNull(s, "settings asset");
        float maxPhi = s.wZones * (1f + s.kappa) + s.wArmy + s.wEconomy + Mathf.Abs(s.wPoints) + Mathf.Abs(s.wRace);
        Assert.Less(maxPhi, 1f, "Σ|w| (with κ) must stay below the ±1 terminal (§7.2)");
        Assert.Greater(s.wZones, s.wArmy, "zones must outweigh army value, or hoarding troops pays (§7.6)");
    }

    // ------------------------------------------------------------------ time-limit tiebreak (decision 28.09)

    static float TerminalFor(BattleResult result, float tiebreakReward)
    {
        var s = ScriptableObject.CreateInstance<RLTrainingSettings>();
        s.timeoutTiebreakReward = tiebreakReward;
        var shaper = new CommanderRewardShaper(s);   // never started: Φ(s_last) = 0, so Terminal = the outcome
        float r = shaper.Terminal(result, aborted: false);
        Object.DestroyImmediate(s);
        return r;
    }

    [Test]
    public void OutlastingTheClockOnArmyValue_PaysOnlyAFraction()
    {
        // Passivity must not earn a full win: commander_006 learned to HOLD (46% → 94%) when it did.
        var byArmy = new BattleResult(TeamType.Red, BattleWinReason.TimeExpired, false, BattleTiebreak.ArmyValue);
        var byDamage = new BattleResult(TeamType.Blue, BattleWinReason.TimeExpired, false, BattleTiebreak.DamageDealt);
        Assert.AreEqual(0.2f, TerminalFor(byArmy, 0.2f), 1e-6f);
        Assert.AreEqual(-0.2f, TerminalFor(byDamage, 0.2f), 1e-6f, "still zero-sum");
    }

    [Test]
    public void TerritoryAndRealWins_StillPayInFull()
    {
        // Holding more zones (rung 1) or more capture progress at the clock is the zone play we want.
        var byZones = new BattleResult(TeamType.Red, BattleWinReason.TimeExpired, false, BattleTiebreak.None);
        var byProgress = new BattleResult(TeamType.Red, BattleWinReason.TimeExpired, false, BattleTiebreak.CaptureProgress);
        var allZones = new BattleResult(TeamType.Blue, BattleWinReason.AllZonesHeld);
        var destroyed = new BattleResult(TeamType.Red, BattleWinReason.ArmyDestroyed);
        Assert.AreEqual(1f, TerminalFor(byZones, 0.2f), 1e-6f);
        Assert.AreEqual(1f, TerminalFor(byProgress, 0.2f), 1e-6f);
        Assert.AreEqual(-1f, TerminalFor(allZones, 0.2f), 1e-6f);
        Assert.AreEqual(1f, TerminalFor(destroyed, 0.2f), 1e-6f);
    }

    [Test]
    public void FillingThePointsBar_PaysInFull()
    {
        // The victory-points race is the zone win now; it must pay a full ±1, never the timeout fraction —
        // even when both bars filled in the same second and a lower rung separated them.
        var race = new BattleResult(TeamType.Red, BattleWinReason.PointsReached);
        var sameSecond = new BattleResult(TeamType.Blue, BattleWinReason.PointsReached, false, BattleTiebreak.ArmyValue);
        var moreZonesAtClock = new BattleResult(TeamType.Red, BattleWinReason.TimeExpired, false, BattleTiebreak.ZonesHeld);
        Assert.AreEqual(1f, TerminalFor(race, 0.2f), 1e-6f);
        Assert.AreEqual(-1f, TerminalFor(sameSecond, 0.2f), 1e-6f);
        Assert.AreEqual(1f, TerminalFor(moreZonesAtClock, 0.2f), 1e-6f);
    }

    [Test]
    public void PointsLead_RaisesPhi_AndARecaptureStillPays()
    {
        // Ahead on points is worth more than level; and from a points DEFICIT, retaking zones still raises Φ —
        // the race is not over until a bar fills, so a comeback is always rewarded.
        float level = CommanderRewardShaper.Phi(Wz, Wa, We, Kappa, 3, 1, 1, 0f, 0f, 100f, 100f, 0.3f, 0.3f, 0.2f, 40f, 40f, 100f);
        float ahead = CommanderRewardShaper.Phi(Wz, Wa, We, Kappa, 3, 1, 1, 0f, 0f, 100f, 100f, 0.3f, 0.3f, 0.2f, 60f, 40f, 100f);
        Assert.Greater(ahead, level);
        float behindLosing = CommanderRewardShaper.Phi(Wz, Wa, We, Kappa, 3, 0, 3, 0f, 0f, 100f, 100f, 0.2f, 0.4f, 0.2f, 10f, 80f, 100f);
        float behindRetook = CommanderRewardShaper.Phi(Wz, Wa, We, Kappa, 3, 2, 1, 0f, 0f, 100f, 100f, 0.33f, 0.27f, 0.2f, 10f, 80f, 100f);
        Assert.Greater(behindRetook, behindLosing);
    }

    // ------------------------------------------------------------------ paying zones (decision 11.10)
    // With RLTrainingSettings.zoneTermCountsPayingZones the runner passes the zones PAYING each side (held, no enemy
    // inside) as zonesMine/zonesTheirs. These pin down what that buys, on the same pure Φ the runner uses.

    [Test]
    public void PayingZones_ContestingAnEnemyFlag_RaisesPhiBeforeAnyBarFills()
    {
        // Enemy holds 2 flags. Our army steps onto one of them: it stops paying them (2 → 1 paying), no bar of ours yet.
        float before = PhiZones(0, 2, 0f, 0f);
        float contesting = PhiZones(0, 1, 0f, 0f);
        Assert.Greater(contesting, before, "contesting must be worth something by itself");
    }

    [Test]
    public void PayingZones_RetakeIsWorthTwiceANeutralCapture()
    {
        float neutralGain = PhiZones(1, 1, 0f, 0f) - PhiZones(0, 1, 0f, 0f);
        float retakeGain = PhiZones(1, 0, 0f, 0f) - PhiZones(0, 1, 0f, 0f);
        Assert.AreEqual(2f * neutralGain, retakeGain, 0.02f);
        Assert.Greater(retakeGain, neutralGain);
    }

    [Test]
    public void PayingZones_ContestThenLeaveLoop_CannotBeFarmed()
    {
        // Step onto an enemy flag (it stops paying), step off (it pays again), forever. A state cycle: it telescopes.
        var phi = new float[Ticks + 1];
        for (int t = 0; t <= Ticks; t++) phi[t] = (t / 10) % 2 == 0 ? PhiZones(0, 1, 0f, 0f) : PhiZones(0, 0, 0f, 0f);
        float[] r = CommanderRewardShaper.EpisodeRewards(Gamma, phi, 0f);
        double g = CommanderRewardShaper.DiscountedReturn(Gamma, r);
        Assert.AreEqual(-phi[0], g, 1e-3, "the discounted shaping return of any path is −Φ(s₀): looping pays nothing");
    }

    [Test]
    public void ShippedSettings_PayingZoneTermOn_AndCaptureProgressWeighted()
    {
        var s = AssetDatabase.LoadAssetAtPath<RLTrainingSettings>("Assets/Data/RL/RLTrainingSettings.asset");
        Assert.IsNotNull(s);
        Assert.IsTrue(s.zoneTermCountsPayingZones, "decision 11.10: Z(s) counts paying zones");
        Assert.GreaterOrEqual(s.kappa, 0.3f, "decision 11.10: capture progress weighted up (half-finished captures)");
    }

    // ------------------------------------------------------------------ projected race R(s) (decision 14.10)

    const float Target = 200f;

    [Test]
    public void Race_IsAntisymmetric_AndBounded()
    {
        var rng = new System.Random(23);
        for (int i = 0; i < 2000; i++)
        {
            float pm = rng.Next(220), pt = rng.Next(220);
            float rm = rng.Next(4), rt = rng.Next(4);
            float left = rng.Next(-5, 600);
            float mine = CommanderRewardShaper.RaceMargin(pm, pt, rm, rt, Target, left);
            float theirs = CommanderRewardShaper.RaceMargin(pt, pm, rt, rm, Target, left);
            Assert.AreEqual(-mine, theirs, 1e-5f, "zero-sum");
            Assert.LessOrEqual(Mathf.Abs(mine), 1f, "bounded");
        }
    }

    [Test]
    public void Race_WithNoZonePaying_EqualsThePointsLead()
    {
        Assert.AreEqual((120f - 80f) / Target, CommanderRewardShaper.RaceMargin(120f, 80f, 0f, 0f, Target, 300f), 1e-6f);
    }

    [Test]
    public void Race_FasterEnemy_LowersIt_EvenWhenLevelOnPoints()
    {
        // Level at 20–20, both on one zone: an even race. The enemy takes a second zone: the race is lost at this pace.
        float even = CommanderRewardShaper.RaceMargin(20f, 20f, 1f, 1f, Target, 545f);
        float behind = CommanderRewardShaper.RaceMargin(20f, 20f, 1f, 2f, Target, 545f);
        Assert.AreEqual(0f, even, 1e-6f);
        Assert.Less(behind, -0.4f, "they reach 200 after 90 s, when we have 110: −0.45");
        // Contest one of their flags so it stops paying and the rates are 1–1: the race is even again, at once.
    }

    [Test]
    public void Race_IsConstant_WhileTheRatesAreConstant()
    {
        // The prediction does not drift as the seconds pass: it only moves when a zone starts or stops paying, so
        // R adds no per-second bonus or penalty of its own (only the γ urgency every potential has).
        float pm = 37f, pt = 52f, rm = 1f, rt = 2f, left = 400f;
        float first = CommanderRewardShaper.RaceMargin(pm, pt, rm, rt, Target, left);
        for (int s = 1; s <= 60; s++)
            Assert.AreEqual(first, CommanderRewardShaper.RaceMargin(pm + rm * s, pt + rt * s, rm, rt, Target, left - s), 1e-5f);
    }

    [Test]
    public void Race_ClockEndsFirst_ComparesTheProjectedPointsAtTheClock()
    {
        // 60 s left, nobody can reach 200: 50 + 60 = 110 against 100 + 0 = 100.
        Assert.AreEqual(10f / Target, CommanderRewardShaper.RaceMargin(50f, 100f, 1f, 0f, Target, 60f), 1e-6f);
    }

    [Test]
    public void Race_ContestThenLeaveLoop_CannotBeFarmed()
    {
        // Step onto an enemy flag (their rate drops), step off (it comes back), forever: a state cycle, so the discounted
        // shaping return of the whole path is −Φ(s₀) — looping pays nothing.
        var phi = new float[Ticks + 1];
        for (int t = 0; t <= Ticks; t++)
            phi[t] = 0.22f * CommanderRewardShaper.RaceMargin(t, t, 1f, (t / 10) % 2 == 0 ? 2f : 1f, Target, Ticks - t);
        double g = CommanderRewardShaper.DiscountedReturn(Gamma, CommanderRewardShaper.EpisodeRewards(Gamma, phi, 0f));
        Assert.AreEqual(-phi[0], g, 1e-3);
    }
}
