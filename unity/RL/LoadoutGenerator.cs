using System.Collections.Generic;
using System.Text;

/// <summary>
/// LoadoutGenerator — buys an opening army for one side from the roster, within a coin budget, the
/// same way a player would in the Landing shop: whole cards, never over budget, leftover coins carried
/// into the battle as starting money (exactly the Landing → battle hand-off).
///
/// Compositions are random per side and per match — part of the environment variety (RL-DESIGN §8.3):
/// a policy that has only ever seen "all infantry" has learned nothing about cavalry. With probability
/// <see cref="MirrorProbability"/> both sides get the SAME composition, so pure skill differences are
/// also represented, not only composition luck.
///
/// Deterministic for a given <see cref="System.Random"/>. Allocation: two small arrays per match.
/// </summary>
public static class LoadoutGenerator
{
    public const float MirrorProbability = 0.3f;

    public struct Loadout
    {
        public int[] CardCounts;
        public int Spent;
        public int Leftover;
    }

    /// <summary>Opening armies for both sides (index 0 = Red, 1 = Blue).</summary>
    public static Loadout[] GeneratePair(ArmyRoster roster, int budget, System.Random rng)
    {
        Loadout red = Generate(roster, budget, rng);
        Loadout blue = rng.NextDouble() < MirrorProbability ? Copy(red) : Generate(roster, budget, rng);
        return new[] { red, blue };
    }

    public static Loadout Generate(ArmyRoster roster, int budget, System.Random rng)
    {
        int cards = roster != null ? roster.cards.Count : 0;
        var counts = new int[cards];
        int money = budget;
        var affordable = new List<int>(cards);

        while (true)
        {
            affordable.Clear();
            for (int i = 0; i < cards; i++)
            {
                ArmyCardDefinition c = roster.cards[i];
                if (c != null && c.cost > 0 && c.cost <= money) affordable.Add(i);
            }
            if (affordable.Count == 0) break;
            int pick = affordable[rng.Next(affordable.Count)];
            counts[pick]++;
            money -= roster.cards[pick].cost;
        }
        return new Loadout { CardCounts = counts, Spent = budget - money, Leftover = money };
    }

    static Loadout Copy(Loadout l) => new Loadout
    {
        CardCounts = (int[])l.CardCounts.Clone(),
        Spent = l.Spent,
        Leftover = l.Leftover
    };

    /// <summary>{"janissary":2,"cavalry":1} — cards by stable display name, for the match log.</summary>
    public static void WriteJson(StringBuilder sb, ArmyRoster roster, Loadout l)
    {
        sb.Append('{');
        bool first = true;
        for (int i = 0; i < l.CardCounts.Length; i++)
        {
            if (l.CardCounts[i] <= 0) continue;
            if (!first) sb.Append(',');
            first = false;
            string key = roster.cards[i] != null ? roster.cards[i].name : "card" + i;
            JsonText.Key(sb, key).Append(l.CardCounts[i]);
        }
        sb.Append('}');
    }
}
