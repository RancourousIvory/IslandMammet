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
    private volatile int generation; // bumped by Reset, so a solve started for another character is thrown away

    /// <summary>Both solver plans, swapped in together so the UI never shows a new one beside an old one.</summary>
    private sealed record Plans(int Generation, WeekPlan? ThisWeek, WeekPlan? NextWeek);
    private volatile Plans plans = new(0, null, null);

    public WeekPlan? SolverThisWeek => plans.Generation == generation ? plans.ThisWeek : null;
    public WeekPlan? SolverNextWeek => plans.Generation == generation ? plans.NextWeek : null;
    public WeekPlan? ImportedThisWeek { get; private set; }
    public WeekPlan? ImportedNextWeek { get; private set; }

    /// <summary>The plan in use: an imported Squawkbot plan when there is one (and preferred), else the solver's.</summary>
    public WeekPlan? ThisWeek => plugin.Config.PreferImportedPlan && ImportedThisWeek != null ? ImportedThisWeek : SolverThisWeek;
    public WeekPlan? NextWeek => plugin.Config.PreferImportedPlan && ImportedNextWeek != null ? ImportedNextWeek : SolverNextWeek;
    public string? Error { get; private set; }
    public bool Busy => running is { IsCompleted: false };

    public Planner(Plugin plugin) => this.plugin = plugin;

    /// <summary>Forgets every plan (logout or character switch).</summary>
    public void Reset()
    {
        generation++;
        lastKey = string.Empty;
        lastCheck = DateTime.MinValue;
        ImportedThisWeek = null;
        ImportedNextWeek = null;
        Error = null;
    }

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
        var popularity = island.PopularityAt(now);
        var today = IslandTime.CycleNumber(now);
        var key = string.Join("|",
            IslandTime.DayStart(now).Ticks, island.Rank, popularity.This, popularity.Next,
            island.LandmarkCount, string.Join(",", island.WorkshopLevels), island.WorkshopsInUse,
            season.SupplyReadHour.Count(h => h >= 0), season.Supply.Sum(s => (long)s.Key * (s.Value[today - 1] + 2)), season.Agenda.Sum(a => a.Value.Sum(w => w.Count)),
            string.Join(",", season.RestCycles), string.Join(",", ch.GameRestDays.Select(d => d.Ticks)), plugin.Config.FollowGameRestDays, island.StockSeenUtc.Ticks / TimeSpan.TicksPerHour,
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
        var nextInput = BuildNextWeek(ch, now);
        var setToday = AgendaMaterials(season, today, HourOf(now));
        var setLater = Enumerable.Range(today + 1, 7 - today).Where(c => IsSet(season, c))
            .ToDictionary(c => c, c => AgendaMaterials(season, c, -1));
        var importedThisWeek = plugin.Config.PreferImportedPlan ? ImportedThisWeek : null;
        var workshops = island.ActiveWorkshopTiers.Length;
        var run = generation;
        running = Task.Run(() =>
        {
            try
            {
                // Today's crafts that haven't started still take materials, so neither week can plan on those.
                var thisWeek = thisInput == null ? null : SolveWithStock(thisInput, Less(thisInput.Stock, setToday), forNextWeek: false);
                WeekPlan? nextWeek = null;
                if (nextInput != null)
                {
                    // Next week gets what's left after this week: crafts set in the agenda, or planned ones for days not set.
                    var stock = Less(nextInput.Stock, setToday);
                    foreach (var day in setLater.Values)
                        stock = Less(stock, day);
                    foreach (var day in (importedThisWeek ?? thisWeek)?.Days ?? [])
                        if (!setLater.ContainsKey(day.Cycle))
                            stock = Less(stock, DayMaterials(day, workshops));
                    nextWeek = SolveWithStock(nextInput, stock, forNextWeek: true);
                }
                plans = new Plans(run, thisWeek, nextWeek);
                if (run == generation)
                    Error = null;
            }
            catch (Exception e)
            {
                if (run == generation)
                    Error = e.Message;
                Plugin.Log.Error(e, "Workshop solver failed");
            }
        });
    }

    private static int HourOf(DateTime now) => (int)(now - IslandTime.DayStart(now)).TotalHours;

    private static bool IsSet(SeasonLog season, int cycle) =>
        season.Agenda.TryGetValue(cycle, out var shops) && shops.Any(s => s.Count > 0);

    /// <summary>Materials for the crafts set on a cycle of this week that start after <paramref name="afterHour"/>.</summary>
    private Dictionary<uint, int> AgendaMaterials(SeasonLog season, int cycle, int afterHour)
    {
        var totals = new Dictionary<uint, int>();
        if (season.Agenda.TryGetValue(cycle, out var shops))
            foreach (var craft in shops.SelectMany(s => s).Where(c => c.StartHour > afterHour))
                AddMaterials(totals, craft.CraftId);
        return totals;
    }

    private Dictionary<uint, int> DayMaterials(DayPlan day, int workshops)
    {
        var totals = new Dictionary<uint, int>();
        if (!day.Rest)
            for (var i = 0; i < workshops; i++)
                foreach (var id in SquawkbotImport.ScheduleFor(day.Main, day.Fourth, i, workshops))
                    AddMaterials(totals, id);
        return totals;
    }

    private void AddMaterials(Dictionary<uint, int> totals, uint craftId)
    {
        if (plugin.Data.Crafts.TryGetValue(craftId, out var craft))
            foreach (var m in craft.Materials)
                totals[m.PouchId] = totals.GetValueOrDefault(m.PouchId) + m.Amount;
    }

    /// <summary>Stock minus some materials, never below zero (null stays null: stock isn't being limited).</summary>
    private static Dictionary<uint, int>? Less(Dictionary<uint, int>? stock, Dictionary<uint, int> used)
    {
        if (stock == null || used.Count == 0)
            return stock;
        var left = new Dictionary<uint, int>(stock);
        foreach (var (id, amount) in used)
            left[id] = Math.Max(0, left.GetValueOrDefault(id) - amount);
        return left;
    }

    /// <summary>Turns an imported Squawkbot week into a plan for the days from <paramref name="firstCycle"/> on.</summary>
    private WeekPlan? FromImport(CharacterState ch, DateTime weekStart, int firstCycle, bool nextWeek)
    {
        if (!ch.ImportedPlans.TryGetValue(weekStart, out var week))
            return null;

        var island = ch.Island;
        var workshops = island.ActiveWorkshopTiers.Length;
        var popularity = island.PopularityAt(DateTime.UtcNow);

        // A saved plan can outlive a game update; leave out crafts the game no longer has.
        var unknown = false;
        List<uint> Known(List<uint> ids)
        {
            var known = ids.Where(plugin.Data.Crafts.ContainsKey).ToList();
            unknown |= known.Count != ids.Count;
            return known;
        }

        var plan = new WeekPlan
        {
            ForNextWeek = nextWeek,
            WeekStart = weekStart,
            Imported = true,
            CreatedUtc = week.ImportedUtc,
            PopularityRow = nextWeek ? popularity.Next : popularity.This,
            Source = $"Squawkbot season {week.Season}" + (week.Rank is { } r ? $" (rank {r})" : ""),
        };

        foreach (var d in week.Days.Where(d => d.Cycle >= firstCycle))
        {
            plan.Days.Add(new DayPlan
            {
                Cycle = d.Cycle,
                Rest = d.Rest,
                Main = Known(d.Main),
                Fourth = workshops >= 4 && d.Fourth != null ? Known(d.Fourth) : null,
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

        if (unknown)
            plan.Notes.Add("Some crafts in this post aren't in the game data any more and were left out. Import a newer post.");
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
        var popularity = island.PopularityAt(now).This;
        if (first > 7 || popularity < 0)
            return null;

        // Rest days still to come: from the game once the agenda has been seen. Otherwise count the ones
        // already taken (cycle 1 counts as rested unless we saw crafts on it).
        var ahead = GameRests(ch, IslandTime.WeekStart(now))?.Where(c => c >= first).ToHashSet();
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
        var hourNow = HourOf(now);
        var groove = island.Groove;
        if (season.Agenda.TryGetValue(today, out var todayShops))
            groove += todayShops.Sum(s => s.Count(a => a.Efficient && a.StartHour > hourNow));

        return Input(ch, IslandTime.WeekStart(now), popularity, first, ahead?.Count ?? Math.Max(0, 2 - restsTaken), ahead,
            groove, candidates, soldBefore);
    }

    private SolverInput? BuildNextWeek(CharacterState ch, DateTime now)
    {
        var popularity = ch.Island.PopularityAt(now).Next;
        if (popularity < 0)
            return null;
        var week = IslandTime.NextWeekStart(now);
        var game = GameRests(ch, week);
        return Input(ch, week, popularity, 1, game?.Count ?? 2, game, 0, new(), new());
    }

    /// <summary>Cycles (1-7) set as rest days in game for a week, or null if that hasn't been seen.</summary>
    private static HashSet<int>? GameRests(CharacterState ch, DateTime weekStart)
    {
        var cycles = ch.GameRestDays.Select(d => (int)(d - weekStart).TotalDays + 1).Where(c => c is >= 1 and <= 7).ToHashSet();
        return cycles.Count > 0 ? cycles : null;
    }

    private SolverInput Input(CharacterState ch, DateTime weekStart, int popularity, int first, int rests, HashSet<int>? gameRests, int groove,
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
            FixedRests = plugin.Config.FollowGameRestDays && gameRests != null ? gameRests : new(),
            WeekStart = weekStart,
            Candidates = candidates,
            SoldBefore = sold,
            Stock = plugin.Config.LimitPlansToStock && island.StockSeenUtc != default
                ? new Dictionary<uint, int>(island.Stock) : null,
            Excluded = new HashSet<uint>(plugin.Config.ExcludedCrafts),
        };
    }

    /// <summary>Re-plans without crafts whose materials run out, until the plan fits the storehouse.</summary>
    private WeekPlan SolveWithStock(SolverInput input, Dictionary<uint, int>? stock, bool forNextWeek)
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
                SoldBefore = input.SoldBefore, Stock = stock, Excluded = excluded,
                FixedRests = input.FixedRests, WeekStart = input.WeekStart,
            };
            plan = new Solver(current).Plan(forNextWeek);
            if (stock == null)
                break;

            var shortages = plan.Materials
                .Select(m => (Id: m.Key, Short: m.Value - stock.GetValueOrDefault(m.Key)))
                .Where(m => m.Short > 0)
                .OrderByDescending(m => m.Short)
                .ToList();
            if (shortages.Count == 0)
                break;

            if (attempt >= 12)
            {
                notes.Add("This plan still needs more than the storehouse has: " +
                          string.Join(", ", shortages.Select(m => $"{m.Short} more {plugin.Data.Pouch(m.Id)}")) + ".");
                break;
            }

            // For each short material, drop the planned craft that uses the most of it. If a craft dropped
            // in this round already uses it, re-plan first to see whether that was enough.
            var dropped = new HashSet<uint>();
            foreach (var shortage in shortages)
            {
                var usage = new Dictionary<uint, int>();
                foreach (var day in plan.Days.Where(d => !d.Rest))
                {
                    foreach (var id in day.Main)
                        usage[id] = usage.GetValueOrDefault(id) + Uses(id, shortage.Id) * day.MainCount;
                    foreach (var id in day.Fourth ?? [])
                        usage[id] = usage.GetValueOrDefault(id) + Uses(id, shortage.Id);
                }
                if (usage.Any(u => u.Value > 0 && dropped.Contains(u.Key)))
                    continue;
                var drop = usage.Where(u => u.Value > 0).OrderByDescending(u => u.Value).First().Key;
                dropped.Add(drop);
                notes.Add($"Left out {plugin.Data.Crafts[drop].Name}: short {shortage.Short} {plugin.Data.Pouch(shortage.Id)}.");
            }
            excluded.UnionWith(dropped);
        }

        plan.Notes.AddRange(notes);
        return plan;
    }

    private int Uses(uint craftId, uint pouchId) =>
        plugin.Data.Crafts[craftId].Materials.Where(m => m.PouchId == pouchId).Sum(m => m.Amount);
}
