using System.Text;
using NUnit.Framework;

/// <summary>
/// TacticsTracker tests — the tactics summary must credit the side that DID the thing: a FLANKED shock on a
/// blue army is a flank red inflicted; a pincer is a shock caused by two or more attacking armies; an attack
/// counts as launched from cover only when enough of the army is concealed; Reset starts a match from zero.
/// </summary>
public class TacticsTrackerTests
{
    static string Json(TacticsTracker t)
    {
        var sb = new StringBuilder();
        t.WriteJson(sb);
        return sb.ToString();
    }

    static string Side(string json, string team)
    {
        int i = json.IndexOf("\"" + team + "\":{");
        return json.Substring(i, json.IndexOf('}', i) - i);
    }

    [Test]
    public void ShockOnBlueArmy_IsCreditedToRed()
    {
        var t = new TacticsTracker();
        t.OnArmyShocked(TeamType.Blue, ShockKind.Flanked, 1);
        t.OnArmyShocked(TeamType.Blue, ShockKind.Surrounded, 3);
        string red = Side(Json(t), "red"), blue = Side(Json(t), "blue");
        StringAssert.Contains("\"flanks\":1", red);
        StringAssert.Contains("\"surrounds\":1", red);
        StringAssert.Contains("\"pincers\":1", red);       // only the 3-army surround is a pincer
        StringAssert.Contains("\"flanks\":0", blue);
    }

    [Test]
    public void AttackFromCover_NeedsHalfTheArmyConcealed()
    {
        var t = new TacticsTracker();
        t.OnAttackOrder(TeamType.Red, 0.2f);
        t.OnAttackOrder(TeamType.Red, TacticsTracker.AmbushConcealedFraction);
        string red = Side(Json(t), "red");
        StringAssert.Contains("\"attack_orders\":2", red);
        StringAssert.Contains("\"ambush_attacks\":1", red);
    }

    [Test]
    public void InitiatedAttackShock_IsNotCounted_AndResetClears()
    {
        var t = new TacticsTracker();
        t.OnArmyShocked(TeamType.Red, ShockKind.InitiatedAttack, 2);
        StringAssert.Contains("\"pincers\":0", Side(Json(t), "blue"));
        t.OnArmyShocked(TeamType.Red, ShockKind.Flanked, 2);
        t.Reset();
        StringAssert.Contains("\"flanks\":0", Side(Json(t), "blue"));
    }
}
