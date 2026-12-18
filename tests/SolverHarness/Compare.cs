using System;
using System.Collections.Generic;
using System.Linq;
using IslandMammet;

/// <summary>Scores a Squawkbot schedule against the solver, for the Season 223 rank 9 comparison.</summary>
public static class Compare
{
    public static void Run(IslandData data)
    {
        uint Id(string name) => data.Crafts.Values.First(c => c.Name == name).Id;
        DayPlan Day(int cycle, params string[] names) =>
            new() { Cycle = cycle, Main = names.Select(Id).ToList(), MainCount = 3 };

        var squawk = new List<DayPlan>
        {
            new() { Cycle = 1, Rest = true },
            Day(2, "Parsnip Salad", "Boiled Egg", "Parsnip Salad", "Boiled Egg", "Butter", "Tomato Relish"),
            Day(3, "Horn", "Hora", "Horn", "Hora"),
            new() { Cycle = 4, Rest = true },
            Day(5, "Brush", "Spruce Round Shield", "Brush", "Spruce Round Shield"),
            Day(6, "Necklace", "Silver Ear Cuffs", "Necklace", "Silver Ear Cuffs"),
            Day(7, "Squid Ink", "Islefish Pie", "Shark Oil", "Islefish Pie"),
        };

        foreach (var tier in new[] { 2, 3 })
        {
            var input = new SolverInput
            {
                Data = data, Rank = 9, WorkshopTiers = [tier, tier, tier], GrooveCap = data.GrooveCapFor(4),
                PopularityRow = 6, FirstCycle = 1, RestsRemaining = 2,
            };
            var solver = new Solver(input);
            var ours = solver.Plan(true);
            var theirs = solver.Score(squawk);
            Console.WriteLine($"\n== Workshop tier {tier} (ratio {data.WorkshopRatioFor(tier)}%), popularity row 6, supply unknown");
            Console.WriteLine($"  Island Mammet plan: {ours.Total:N0}");
            Console.WriteLine($"  Squawkbot schedule scored with unknown supply: {theirs.Sum(t => t.Value):N0}  [{string.Join(", ", theirs.Select(t => $"C{t.Cycle} {t.Value:N0}"))}]");
        }

        // What supply would Squawkbot's numbers need? Grooveless value per day at tier 3 for each supply tier.
        Console.WriteLine("\n== Squawkbot grooveless values vs. model at Workshop III, by assumed supply tier for every craft that day");
        var reported = new Dictionary<int, int> { [2] = 2937, [3] = 4182, [5] = 4644, [6] = 4443, [7] = 3696 };
        foreach (var day in squawk.Where(d => !d.Rest))
        {
            var line = $"  C{day.Cycle} reported {reported[day.Cycle]}:";
            for (var t = 0; t < 5; t++)
            {
                var v = Grooveless(data, day.Main, 3, 6, t) * 3;
                line += $"  {SupplyModel.TierName[t][..4]}={v}";
            }
            Console.WriteLine(line);
        }
        Console.WriteLine("  popularity: " + string.Join(", ", squawk.Where(d => !d.Rest).SelectMany(d => d.Main).Distinct()
            .Select(id => $"{data.Crafts[id].Name} {data.PopularityRatioFor(6, id)}%")));
    }

    /// <summary>One workshop's grooveless value if every craft sits at the given supply tier (ignores same-day supply drift).</summary>
    private static int Grooveless(IslandData data, List<uint> seq, int tier, int pop, int supplyTier)
    {
        var total = 0;
        CraftInfo? prev = null;
        foreach (var id in seq)
        {
            var c = data.Crafts[id];
            var eff = prev != null && prev.Id != c.Id && c.SharesTheme(prev);
            var cv = MathF.Floor(c.BaseValue * (data.WorkshopRatioFor(tier) / 100f));
            var v = (int)MathF.Floor(cv * (data.PopularityRatioFor(pop, id) / 100f) * (SupplyModel.TierRatio[supplyTier] / 100f));
            total += v * (eff ? 2 : 1);
            prev = c;
        }
        return total;
    }
}

public static class PopularityFit
{
    /// <summary>Which popularity rows can produce Squawkbot's reported grooveless values at all.</summary>
    public static void Run(IslandData data)
    {
        uint Id(string name) => data.Crafts.Values.First(c => c.Name == name).Id;
        var days = new (int Reported, string[] Seq)[]
        {
            (2937, ["Parsnip Salad", "Boiled Egg", "Parsnip Salad", "Boiled Egg", "Butter", "Tomato Relish"]),
            (4182, ["Horn", "Hora", "Horn", "Hora"]),
            (4644, ["Brush", "Spruce Round Shield", "Brush", "Spruce Round Shield"]),
            (4443, ["Necklace", "Silver Ear Cuffs", "Necklace", "Silver Ear Cuffs"]),
            (3696, ["Squid Ink", "Islefish Pie", "Shark Oil", "Islefish Pie"]),
        };
        foreach (var tier in new[] { 3, 4 })
        {
            var best = Enumerable.Range(0, data.Popularity.Length).Select(row => (row, n: days.Count(d =>
            {
                var seq = d.Seq.Select(Id).ToList();
                var max = Value(data, seq, row, 0, tier) * 3;
                var min = Value(data, seq, row, 4, tier) * 3;
                return d.Reported <= max && d.Reported >= min;
            }))).OrderByDescending(x => x.n).Take(6).ToList();
            Console.WriteLine($"  tier {tier}: best rows " + string.Join(", ", best.Select(b => $"row {b.row}={b.n}/5")));
        }
    }

    private static int Value(IslandData data, List<uint> seq, int pop, int supplyTier, int tier)
    {
        var total = 0; CraftInfo? prev = null;
        foreach (var id in seq)
        {
            var c = data.Crafts[id];
            var eff = prev != null && prev.Id != c.Id && c.SharesTheme(prev);
            var cv = MathF.Floor(c.BaseValue * (data.WorkshopRatioFor(tier) / 100f));
            total += (int)MathF.Floor(cv * (data.PopularityRatioFor(pop, id) / 100f) * (SupplyModel.TierRatio[supplyTier] / 100f)) * (eff ? 2 : 1);
            prev = c;
        }
        return total;
    }
}
