using System;
using System.Collections.Generic;
using System.Linq;

namespace IslandMammet;

public sealed class SolverInput
{
    public required IslandData Data { get; init; }
    public int Rank { get; init; }

    /// <summary>Tier (1-5) of each built workshop.</summary>
    public required int[] WorkshopTiers { get; init; }
    public int GrooveStart { get; init; }
    public int GrooveCap { get; init; }
    public int PopularityRow { get; init; }

    /// <summary>First cycle (1-7) to plan.</summary>
    public int FirstCycle { get; init; }

    /// <summary>Rest days still to take from <see cref="FirstCycle"/> on.</summary>
    public int RestsRemaining { get; init; }

    /// <summary>Cycles that must be rest days (part of <see cref="RestsRemaining"/>), e.g. the ones set in game.</summary>
    public HashSet<int> FixedRests { get; init; } = new();

    /// <summary>Start of the island week being planned.</summary>
    public DateTime WeekStart { get; init; }

    /// <summary>Craft → paths still possible. Missing = all 12.</summary>
    public Dictionary<uint, List<int>> Candidates { get; init; } = new();

    /// <summary>Craft → already sold this season before <see cref="FirstCycle"/>.</summary>
    public Dictionary<uint, int> SoldBefore { get; init; } = new();

    /// <summary>Storehouse stock, or null to ignore materials.</summary>
    public Dictionary<uint, int>? Stock { get; init; }

    public HashSet<uint> Excluded { get; init; } = new();
}

public sealed class DayPlan
{
    public int Cycle { get; init; }
    public bool Rest { get; set; }

    /// <summary>Schedule for the first workshops (all of them if <see cref="Fourth"/> is null).</summary>
    public List<uint> Main { get; set; } = new();

    /// <summary>Different schedule for the last workshop, or null.</summary>
    public List<uint>? Fourth { get; set; }
    public int MainCount { get; set; }
    public double Value { get; set; }

    /// <summary>Share of the day's value whose supply tier is already certain (0-1).</summary>
    public double Certainty { get; set; }
}

public sealed class WeekPlan
{
    public List<DayPlan> Days { get; } = new();
    public double Total => Days.Sum(d => d.Value);
    public Dictionary<uint, int> Materials { get; } = new();
    public List<string> Notes { get; } = new();
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public int PopularityRow { get; init; }
    public bool ForNextWeek { get; init; }

    /// <summary>Start of the island week this plan is for.</summary>
    public DateTime WeekStart { get; init; }

    /// <summary>"Island Mammet" for solver plans, or a description of the imported post.</summary>
    public string Source { get; init; } = "Island Mammet";
    public bool Imported { get; init; }
}

/// <summary>
/// Plans workshop agendas to maximise cowries. Every plan fills all 24 hours (workshop XP is a flat
/// 70/hour, so a full day is the only thing that matters for rank). Values use the game's formula;
/// unknown supply paths are averaged over the paths still possible.
/// </summary>
public sealed class Solver
{
    private const int TopPerState = 24;
    private const int TopSequences = 40;

    private readonly SolverInput input;
    private readonly List<CraftInfo> crafts;

    public Solver(SolverInput input)
    {
        this.input = input;
        crafts = input.Data.Crafts.Values
            .Where(c => c.LevelReq <= input.Rank && c.Hours > 0 && !input.Excluded.Contains(c.Id))
            .ToList();
    }

    public WeekPlan Plan(bool forNextWeek)
    {
        var plan = new WeekPlan { PopularityRow = input.PopularityRow, ForNextWeek = forNextWeek, WeekStart = input.WeekStart };
        if (input.WorkshopTiers.Length == 0 || crafts.Count == 0)
        {
            plan.Notes.Add("No workshops built or no crafts unlocked yet.");
            return plan;
        }

        var cycles = Enumerable.Range(input.FirstCycle, 8 - input.FirstCycle).ToList();
        var rests = new HashSet<int>(input.FixedRests.Where(cycles.Contains));
        var restsLeft = Math.Max(0, input.RestsRemaining - rests.Count);
        if (input.FirstCycle == 1 && restsLeft > 0 && !rests.Contains(1))
        {
            rests.Add(1); // cycle 1 is always worth resting: nothing has peaked yet
            restsLeft--;
        }

        // Pass 1: plan every day, then rest on the weakest remaining days.
        var days = PlanDays(cycles, rests);
        if (restsLeft > 0)
        {
            foreach (var d in days.Where(d => !d.Rest).OrderBy(d => d.Value).Take(restsLeft))
                rests.Add(d.Cycle);

            // Pass 2 with the rest days fixed.
            days = PlanDays(cycles, rests);
        }
        plan.Days.AddRange(days);

        var impossible = days.Where(d => d.Rest && !rests.Contains(d.Cycle)).Select(d => d.Cycle).ToList();
        if (impossible.Count > 0)
            plan.Notes.Add($"No full day of crafts is possible on cycle {string.Join(", ", impossible)} with the crafts allowed. " +
                           "Gather materials or exclude fewer crafts.");

        foreach (var day in plan.Days.Where(d => !d.Rest))
        {
            AddMaterials(plan.Materials, day.Main, day.MainCount);
            if (day.Fourth != null)
                AddMaterials(plan.Materials, day.Fourth, 1);
        }
        return plan;
    }

    /// <summary>Scores a given set of days (e.g. someone else's schedule) with this solver's model.</summary>
    public List<(int Cycle, double Value, double Certain)> Score(IEnumerable<DayPlan> days)
    {
        var sold = new Dictionary<uint, int>(input.SoldBefore);
        var groove = input.GrooveStart;
        var result = new List<(int, double, double)>();
        foreach (var day in days.OrderBy(d => d.Cycle))
        {
            if (day.Rest)
                continue;
            valueCache.Clear();
            var r = Simulate(day.Cycle, day, groove, sold, apply: true);
            groove = r.GrooveEnd;
            result.Add((day.Cycle, r.Value, r.CertainValue));
        }
        return result;
    }

    private List<DayPlan> PlanDays(List<int> cycles, HashSet<int> rests)
    {
        var sold = new Dictionary<uint, int>(input.SoldBefore);
        var groove = input.GrooveStart;
        var days = new List<DayPlan>();

        foreach (var cycle in cycles)
        {
            if (rests.Contains(cycle))
            {
                days.Add(new DayPlan { Cycle = cycle, Rest = true });
                continue;
            }

            valueCache.Clear(); // values depend on the cycle
            var day = BestDay(cycle, groove, sold);
            var result = Simulate(cycle, day, groove, sold, apply: true);
            groove = result.GrooveEnd;
            days.Add(day);
        }
        return days;
    }

    // ------------------------------------------------------------- one day

    private DayPlan BestDay(int cycle, int groove, Dictionary<uint, int> sold)
    {
        var sequences = CandidateSequences(cycle, groove, sold);
        var n = input.WorkshopTiers.Length;
        var best = new DayPlan { Cycle = cycle, Value = double.MinValue };

        foreach (var main in sequences)
        {
            if (n < 4)
            {
                var d = new DayPlan { Cycle = cycle, Main = main, MainCount = n };
                Score(d);
                continue;
            }

            foreach (var fourth in sequences)
            {
                var d = new DayPlan
                {
                    Cycle = cycle,
                    Main = main,
                    MainCount = 3,
                    Fourth = fourth.SequenceEqual(main) ? null : fourth,
                };
                if (d.Fourth == null) d.MainCount = 4;
                Score(d);
            }
        }
        if (best.Main.Count == 0)
            return new DayPlan { Cycle = cycle, Rest = true }; // nothing fills 24 hours
        return best;

        void Score(DayPlan d)
        {
            var r = Simulate(cycle, d, groove, sold, apply: false);
            if (r.Value <= best.Value)
                return;
            d.Value = r.Value;
            d.Certainty = r.Value > 0 ? r.CertainValue / r.Value : 0;
            best = d;
        }
    }

    /// <summary>
    /// Top full-day (24h) craft sequences by approximate value, found with a DP over (hours used, last craft).
    /// Ignores same-day supply changes and groove growth; the exact simulation re-scores them.
    /// </summary>
    private List<List<uint>> CandidateSequences(int cycle, int groove, Dictionary<uint, int> sold)
    {
        var tier = input.WorkshopTiers.Max();
        var unit = crafts.ToDictionary(c => c.Id, c => ExpectedValue(c, cycle, tier, groove, Sold(sold, c.Id)).Value);

        // Which crafts may follow which (never the same one twice in a row), and which pairs share a theme.
        var followers = crafts.ToDictionary(c => c.Id, c => crafts.Where(n => n.Id != c.Id)
            .Select(n => (Craft: n, Add: unit[n.Id] * (n.SharesTheme(c) ? 2 : 1))).ToArray());

        // states[hours][craft] = best partial sequences ending with that craft at that hour
        var states = new Dictionary<uint, Bucket>[25];
        for (var h = 0; h <= 24; h++)
            states[h] = new();

        foreach (var c in crafts)
            if (c.Hours <= 24)
                BucketFor(states[c.Hours], c.Id).Push(unit[c.Id], c.Id, null);

        for (var h = 1; h < 24; h++)
        {
            foreach (var (lastId, from) in states[h])
            {
                foreach (var (next, add) in followers[lastId])
                {
                    var end = h + next.Hours;
                    if (end > 24)
                        continue;
                    var to = BucketFor(states[end], next.Id);
                    foreach (var p in from.Items)
                        to.Push(p.Value + add, next.Id, p);
                }
            }
        }

        return states[24].Values.SelectMany(b => b.Items)
            .OrderByDescending(x => x.Value)
            .Take(TopSequences)
            .Select(x => x.ToSequence())
            .ToList();

        static Bucket BucketFor(Dictionary<uint, Bucket> state, uint craft)
        {
            if (!state.TryGetValue(craft, out var bucket))
                state[craft] = bucket = new Bucket();
            return bucket;
        }
    }

    /// <summary>The best partial days ending with one craft at one hour (at least the top <see cref="TopPerState"/>).</summary>
    private sealed class Bucket
    {
        private double cutoff = double.MinValue; // anything below this can't make the top any more

        public List<Partial> Items { get; } = new(TopPerState * 2 + 1);

        public void Push(double value, uint craft, Partial? before)
        {
            if (value < cutoff)
                return;
            Items.Add(new Partial(value, craft, before));
            if (Items.Count <= TopPerState * 2)
                return;
            Items.Sort(static (a, b) => b.Value.CompareTo(a.Value));
            Items.RemoveRange(TopPerState, Items.Count - TopPerState);
            cutoff = Items[^1].Value;
        }
    }

    /// <summary>A partial day: its last craft, and the partial day before it.</summary>
    private sealed record Partial(double Value, uint Craft, Partial? Before)
    {
        public List<uint> ToSequence()
        {
            var seq = new List<uint>();
            for (var p = this; p != null; p = p.Before)
                seq.Add(p.Craft);
            seq.Reverse();
            return seq;
        }
    }

    private readonly record struct SimResult(double Value, double CertainValue, int GrooveEnd);

    private readonly List<(int Tier, CraftInfo Craft, bool Efficient)>[] finishes =
        Enumerable.Range(0, 25).Select(_ => new List<(int, CraftInfo, bool)>()).ToArray();
    private readonly int[] efficientStarts = new int[25];
    private readonly Dictionary<uint, int> today = new();

    /// <summary>Hour-by-hour value of a day, following the game's rules for groove and supply.</summary>
    private SimResult Simulate(int cycle, DayPlan day, int groove, Dictionary<uint, int> sold, bool apply)
    {
        // Finishes and efficient starts by hour. The buffers are reused: this runs thousands of times a day planned.
        Array.Clear(efficientStarts);
        foreach (var list in finishes)
            list.Clear();
        today.Clear();

        for (var i = 0; i < input.WorkshopTiers.Length; i++)
        {
            var h = 0;
            CraftInfo? prev = null;
            foreach (var id in day.Fourth != null && i == input.WorkshopTiers.Length - 1 ? day.Fourth : day.Main)
            {
                var c = input.Data.Crafts[id];
                var eff = prev != null && prev.Id != c.Id && c.SharesTheme(prev);
                if (eff && h <= 24) efficientStarts[h]++;
                h += c.Hours;
                if (h <= 24) finishes[h].Add((input.WorkshopTiers[i], c, eff));
                prev = c;
            }
        }

        double total = 0, certain = 0;
        var g = groove;
        for (var hour = 0; hour <= 24; hour++)
        {
            foreach (var f in finishes[hour])
            {
                var (v, sure) = ExpectedValue(f.Craft, cycle, f.Tier, g, Sold(sold, f.Craft.Id) + Sold(today, f.Craft.Id));
                v *= f.Efficient ? 2 : 1;
                total += v;
                if (sure) certain += v;
            }
            foreach (var f in finishes[hour])
                today[f.Craft.Id] = Sold(today, f.Craft.Id) + (f.Efficient ? 2 : 1);

            g = Math.Min(input.GrooveCap, g + efficientStarts[hour]);
        }

        if (apply)
            foreach (var (id, qty) in today)
                sold[id] = Sold(sold, id) + qty;

        return new SimResult(total, certain, g);
    }

    /// <summary>Values already worked out for the current cycle, by craft, workshop tier, groove and quantity sold.</summary>
    private readonly Dictionary<(uint, int, int, int), (double Value, bool Certain)> valueCache = new();

    private (double Value, bool Certain) ExpectedValue(CraftInfo c, int cycle, int workshopTier, int groove, int soldSoFar)
    {
        var key = (c.Id, workshopTier, groove, soldSoFar);
        if (!valueCache.TryGetValue(key, out var v))
            valueCache[key] = v = ComputeValue(c, cycle, workshopTier, groove, soldSoFar);
        return v;
    }

    /// <summary>Value of one (non-efficient) craft, averaged over its possible supply paths.</summary>
    private (double Value, bool Certain) ComputeValue(CraftInfo c, int cycle, int workshopTier, int groove, int soldSoFar)
    {
        var paths = input.Candidates.TryGetValue(c.Id, out var p) ? p : null;
        var count = paths?.Count ?? SupplyModel.Patterns;
        var pop = input.Data.PopularityRatioFor(input.PopularityRow, c.Id) / 100f;
        var craftValue = MathF.Floor(c.BaseValue * (input.Data.WorkshopRatioFor(workshopTier) / 100f) * ((100 + groove) / 100f));

        double sum = 0;
        int? firstTier = null;
        var sameTier = true;
        for (var i = 0; i < count; i++)
        {
            var path = paths?[i] ?? i;
            var tier = SupplyModel.Tier(SupplyModel.BaseSupply(path, cycle) + soldSoFar);
            firstTier ??= tier;
            sameTier &= tier == firstTier;
            sum += MathF.Floor(craftValue * pop * (SupplyModel.TierRatio[tier] / 100f));
        }
        return (sum / count, sameTier);
    }

    private static int Sold(Dictionary<uint, int> sold, uint id) => sold.TryGetValue(id, out var n) ? n : 0;

    private void AddMaterials(Dictionary<uint, int> totals, List<uint> seq, int times)
    {
        foreach (var id in seq)
            foreach (var m in input.Data.Crafts[id].Materials)
                totals[m.PouchId] = (totals.TryGetValue(m.PouchId, out var n) ? n : 0) + m.Amount * times;
    }
}
