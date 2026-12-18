using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace IslandMammet;

/// <summary>
/// Turns what the tracker has seen into solver input, runs the solver off the game thread and keeps
/// the latest plans for this week and next week.
/// </summary>
public sealed class Planner
{
    private readonly Plugin plugin;
    private string lastKey = string.Empty;
    private Task? running;
    private DateTime lastCheck = DateTime.MinValue;

    public WeekPlan? SolverThisWeek { get; private set; }
    public WeekPlan? SolverNextWeek { get; private set; }
    public WeekPlan? ImportedThisWeek { get; private set; }
    public WeekPlan? ImportedNextWeek { get; private set; }

    /// <summary>The plan in use: an imported Squawkbot plan when there is one (and preferred), else the solver's.</summary>
    public WeekPlan? ThisWeek => plugin.Config.PreferImportedPlan && ImportedThisWeek != null ? ImportedThisWeek : SolverThisWeek;
    public WeekPlan? NextWeek => plugin.Config.PreferImportedPlan && ImportedNextWeek != null ? ImportedNextWeek : SolverNextWeek;
    public string? Error { get; private set; }
    public bool Busy => running is { IsCompleted: false };

    public Planner(Plugin plugin) => this.plugin = plugin;

    /// <summary>Called from the framework loop; re-plans when anything relevant changed.</summary>
    public void Update(CharacterState ch, DateTime now, bool force = false)
    {
        if (Busy || (!force && (now - lastCheck).TotalSeconds < 5))
            return;
        lastCheck = now;

        var island = ch.Island;
        if (island.SeenUtc == default || island.Rank == 0)
            return;

        var season = Tracker.EnsureSeason(ch, now);
        var key = string.Join("|",
            IslandTime.DayStart(now).Ticks, island.Rank, island.CurrentPopularity, island.NextPopularity,
            island.LandmarkCount, string.Join(",", island.WorkshopLevels), island.WorkshopsInUse,
            season.SupplyReadHour.Count(h => h >= 0), season.Agenda.Sum(a => a.Value.Sum(w => w.Count)),
            string.Join(",", season.RestCycles), island.StockSeenUtc.Ticks / TimeSpan.TicksPerHour,
            plugin.Config.LimitPlansToStock, string.Join(",", plugin.Config.ExcludedCrafts.OrderBy(x => x)),
            string.Join(",", ch.ImportedPlans.Values.Select(p => p.ImportedUtc.Ticks)));
        if (!force && key == lastKey)
            return;
        lastKey = key;

        // Imported plans are cheap to rebuild; do it here.
        ch.ImportedPlans = ch.ImportedPlans.Where(p => p.Key >= IslandTime.WeekStart(now))
            .ToDictionary(p => p.Key, p => p.Value);
        ImportedThisWeek = FromImport(ch, IslandTime.WeekStart(now), IslandTime.CycleNumber(now) + 1, false);
        ImportedNextWeek = FromImport(ch, IslandTime.NextWeekStart(now), 1, true);

        // Copy everything the solver needs while on the game thread.
        var thisInput = BuildThisWeek(ch, season, now);
        var nextInput = BuildNextWeek(ch);
        running = Task.Run(() =>
        {
            try
            {
                SolverThisWeek = thisInput == null ? null : SolveWithStock(thisInput, forNextWeek: false);
                SolverNextWeek = nextInput == null ? null : SolveWithStock(nextInput, forNextWeek: true);
                Error = null;
            }
            catch (Exception e)
            {
                Error = e.Message;
                Plugin.Log.Error(e, "Workshop solver failed");
            }
        });
    }

    /// <summary>Turns an imported Squawkbot week into a plan for the days from <paramref name="firstCycle"/> on.</summary>
    private WeekPlan? FromImport(CharacterState ch, DateTime weekStart, int firstCycle, bool nextWeek)
    {
        if (!ch.ImportedPlans.TryGetValue(weekStart, out var week))
            return null;

        var island = ch.Island;
        var workshops = island.ActiveWorkshopTiers.Length;
        var plan = new WeekPlan
        {
            ForNextWeek = nextWeek,
            Imported = true,
            CreatedUtc = week.ImportedUtc,
            PopularityRow = nextWeek ? island.NextPopularity : island.CurrentPopularity,
            Source = $"Squawkbot season {week.Season}" + (week.Rank is { } r ? $" (rank {r})" : ""),
        };

        foreach (var d in week.Days.Where(d => d.Cycle >= firstCycle))
        {
            plan.Days.Add(new DayPlan
            {
                Cycle = d.Cycle,
                Rest = d.Rest,
                Main = d.Main,
                Fourth = workshops >= 4 ? d.Fourth : null,
                MainCount = workshops >= 4 && d.Fourth != null ? 3 : workshops,
                Value = d.Value ?? 0,
                Certainty = 1,
            });
        }

        foreach (var day in plan.Days.Where(d => !d.Rest))
        {
            for (var i = 0; i < workshops; i++)
                foreach (var id in SquawkbotImport.ScheduleFor(day.Main, day.Fourth, i, workshops))
                    foreach (var m in plugin.Data.Crafts[id].Materials)
                        plan.Materials[m.PouchId] = plan.Materials.GetValueOrDefault(m.PouchId) + m.Amount;
        }

        plan.Notes.Add("Values are Squawkbot's estimates (with groove where given).");
        var locked = plan.Days.SelectMany(d => d.Main.Concat(d.Fourth ?? []))
            .Distinct().Where(id => plugin.Data.Crafts[id].LevelReq > island.Rank).ToList();
        if (locked.Count > 0)
            plan.Notes.Add("Not unlocked at your rank: " + string.Join(", ", locked.Select(id => plugin.Data.Crafts[id].Name)) + ".");
        if (week.Rank is { } rank && rank != island.Rank)
            plan.Notes.Add($"This post is for rank {rank}; your island is rank {island.Rank}.");
        if (week.Days.Any(d => d.Fourth != null) && workshops < 4)
            plan.Notes.Add($"The post has a separate 4th-workshop schedule; you have {workshops} workshops, so all of them use the first schedule.");

        var shortages = plan.Materials.Where(m => island.StockSeenUtc != default && island.Stock.GetValueOrDefault(m.Key) < m.Value)
            .Select(m => $"{plugin.Data.Pouch(m.Key)} ({island.Stock.GetValueOrDefault(m.Key)}/{m.Value})").ToList();
        if (shortages.Count > 0)
            plan.Notes.Add("Short for this plan: " + string.Join(", ", shortages) + ".");
        return plan;
    }

    private SolverInput? BuildThisWeek(CharacterState ch, SeasonLog season, DateTime now)
    {
        var island = ch.Island;
        var today = IslandTime.CycleNumber(now);
        var first = today + 1; // today's agenda is already running
        if (first > 7 || island.CurrentPopularity < 0)
            return null;

        // Rest days already taken. Cycle 1 counts as rested unless we saw crafts on it.
        var restsTaken = Enumerable.Range(1, today)
            .Count(c => season.RestCycles.Contains(c) || (c == 1 && !season.Agenda.ContainsKey(1)));

        var soldBefore = new Dictionary<uint, int>();
        foreach (var (cycle, shops) in season.Agenda.Where(a => a.Key < first))
            foreach (var shop in shops)
                foreach (var c in shop)
                    soldBefore[c.CraftId] = soldBefore.GetValueOrDefault(c.CraftId) + (c.Efficient ? 2 : 1);

        int SoldBy(uint craft, int cycle, int hour)
        {
            var n = 0;
            foreach (var (c, shops) in season.Agenda)
            {
                if (c > cycle) continue;
                foreach (var shop in shops)
                    foreach (var a in shop)
                        if (a.CraftId == craft && (c < cycle || a.StartHour + a.Hours <= hour))
                            n += a.Efficient ? 2 : 1;
            }
            return n;
        }

        var candidates = new Dictionary<uint, List<int>>();
        foreach (var id in plugin.Data.Crafts.Keys)
        {
            season.Supply.TryGetValue(id, out var obs);
            candidates[id] = SupplyModel.Candidates(obs, season.SupplyReadHour, (c, h) => SoldBy(id, c, h));
        }

        // Groove: current value plus efficient crafts still to start today.
        var hourNow = (int)(now - IslandTime.DayStart(now)).TotalHours;
        var groove = island.Groove;
        if (season.Agenda.TryGetValue(today, out var todayShops))
            groove += todayShops.Sum(s => s.Count(a => a.Efficient && a.StartHour > hourNow));

        return Input(ch, island.CurrentPopularity, first, Math.Max(0, 2 - restsTaken), groove, candidates, soldBefore);
    }

    private SolverInput? BuildNextWeek(CharacterState ch)
    {
        var island = ch.Island;
        if (island.NextPopularity < 0)
            return null;
        return Input(ch, island.NextPopularity, 1, 2, 0, new(), new());
    }

    private SolverInput Input(CharacterState ch, int popularity, int first, int rests, int groove,
                              Dictionary<uint, List<int>> candidates, Dictionary<uint, int> sold)
    {
        var island = ch.Island;
        var cap = plugin.Data.GrooveCapFor(island.LandmarkCount);
        return new SolverInput
        {
            Data = plugin.Data,
            Rank = island.Rank,
            WorkshopTiers = island.ActiveWorkshopTiers,
            GrooveStart = Math.Min(groove, cap),
            GrooveCap = cap,
            PopularityRow = popularity,
            FirstCycle = first,
            RestsRemaining = rests,
            Candidates = candidates,
            SoldBefore = sold,
            Stock = plugin.Config.LimitPlansToStock && island.StockSeenUtc != default
                ? new Dictionary<uint, int>(island.Stock) : null,
            Excluded = new HashSet<uint>(plugin.Config.ExcludedCrafts),
        };
    }

    /// <summary>Re-plans without crafts whose materials run out, until the plan fits the storehouse.</summary>
    private WeekPlan SolveWithStock(SolverInput input, bool forNextWeek)
    {
        var excluded = new HashSet<uint>(input.Excluded);
        var notes = new List<string>();
        WeekPlan plan;
        for (var attempt = 0; ; attempt++)
        {
            var current = new SolverInput
            {
                Data = input.Data, Rank = input.Rank, WorkshopTiers = input.WorkshopTiers,
                GrooveStart = input.GrooveStart, GrooveCap = input.GrooveCap, PopularityRow = input.PopularityRow,
                FirstCycle = input.FirstCycle, RestsRemaining = input.RestsRemaining, Candidates = input.Candidates,
                SoldBefore = input.SoldBefore, Stock = input.Stock, Excluded = excluded,
            };
            plan = new Solver(current).Plan(forNextWeek);
            if (input.Stock == null || attempt >= 12)
                break;

            var shortage = plan.Materials
                .Select(m => (Id: m.Key, Short: m.Value - input.Stock.GetValueOrDefault(m.Key)))
                .Where(m => m.Short > 0)
                .OrderByDescending(m => m.Short)
                .FirstOrDefault();
            if (shortage.Short <= 0)
                break;

            // Drop the planned craft that uses the most of the short material.
            var usage = new Dictionary<uint, int>();
            foreach (var day in plan.Days.Where(d => !d.Rest))
            {
                foreach (var id in day.Main)
                    usage[id] = usage.GetValueOrDefault(id) + Uses(id, shortage.Id) * day.MainCount;
                foreach (var id in day.Fourth ?? [])
                    usage[id] = usage.GetValueOrDefault(id) + Uses(id, shortage.Id);
            }
            var drop = usage.Where(u => u.Value > 0).OrderByDescending(u => u.Value).Select(u => u.Key).FirstOrDefault();
            if (drop == 0)
                break;
            excluded.Add(drop);
            notes.Add($"Left out {plugin.Data.Crafts[drop].Name}: short {shortage.Short} {plugin.Data.Pouch(shortage.Id)}.");
        }

        plan.Notes.AddRange(notes);
        return plan;
    }

    private int Uses(uint craftId, uint pouchId) =>
        plugin.Data.Crafts[craftId].Materials.Where(m => m.PouchId == pouchId).Sum(m => m.Amount);
}
