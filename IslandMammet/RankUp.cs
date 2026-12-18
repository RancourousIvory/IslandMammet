using System;
using System.Collections.Generic;
using System.Linq;

namespace IslandMammet;

public sealed record TodoMaterial(uint PouchId, string Name, int Have, int Need)
{
    public int Short => Math.Max(0, Need - Have);
}

public sealed record NeededRow(uint PouchId, string Name, int Have, int Need, MaterialSource Source)
{
    /// <summary>Title of the nearest-to-ready rank-up item that needs this material, if any.</summary>
    public string? NextBuild { get; init; }

    public int Left => Math.Max(0, Need - Have);
    public bool Done => Left == 0;
}

public enum TodoKind { Upgrade, NewBuilding, Landmark, Tool }

public sealed record TodoItem(string Title, int RankReq, bool AvailableNow, List<TodoMaterial> Materials, string? Note = null)
{
    public bool Ready => Materials.All(m => m.Short == 0);
    public TodoKind Kind { get; init; } = TodoKind.Upgrade;

    /// <summary>For tools: the MJIRecipe row, so it can be ticked as already made.</summary>
    public uint? RecipeId { get; init; }

    /// <summary>Approximate island XP for doing this (all copies), from community guides; null if not known.</summary>
    public int? Xp { get; init; }

    /// <summary>Unlocked, and the storehouse already covers it.</summary>
    public bool ReadyNow => AvailableNow && Ready;
}

public sealed class RankUpStatus
{
    public int Rank { get; init; }
    public bool MaxRank { get; init; }
    public uint Xp { get; init; }
    public uint XpNeeded { get; init; }
    public string Vision { get; init; } = string.Empty;
    public string Objective { get; init; } = string.Empty;

    /// <summary>Workshop XP per day at a full schedule (70/hour/workshop, 5 of 7 days).</summary>
    public double XpPerDay { get; init; }
    public double? DaysToRank => XpPerDay <= 0 || MaxRank ? null : Math.Max(0, XpNeeded - (double)Xp) / XpPerDay;
    public uint WorkshopXpThisWeek { get; init; }

    public List<TodoItem> Items { get; } = new();

    /// <summary>Things that can be built or crafted right now with what's in the storehouse.</summary>
    public List<TodoItem> ReadyNow => Items.Where(i => i.ReadyNow).ToList();

    /// <summary>Approximate XP of everything in <see cref="ReadyNow"/> whose XP is known.</summary>
    public int ReadyXp => ReadyNow.Sum(i => i.Xp ?? 0);

    /// <summary>Island quest waiting (the objective asks you to speak or report to someone), or null.</summary>
    public string? QuestWaiting { get; init; }

    /// <summary>Free building plots / landmark slots.</summary>
    public int FreePlots { get; init; }
    public int FreeLandmarkSlots { get; init; }

    /// <summary>
    /// ReSanctuary-style todo list: every material the rank-up items need, totalled, with the
    /// storehouse count and where to get it. Optionally includes items that unlock at the next rank.
    /// </summary>
    public List<NeededRow> Needed(IslandData data, bool includeNextRank)
    {
        // The available item closest to ready (fewest materials short) is "next build": its materials
        // come first, so gathering goes where it unlocks the next XP chunk soonest.
        var next = NextBuild;
        var nextIds = next?.Materials.Where(m => m.Short > 0).Select(m => m.PouchId).ToHashSet() ?? new HashSet<uint>();
        return Items.Where(i => i.AvailableNow || includeNextRank)
            .SelectMany(i => i.Materials)
            .GroupBy(m => m.PouchId)
            .Select(g => new NeededRow(g.Key, g.First().Name, g.First().Have, g.Sum(m => m.Need),
                data.Sources.TryGetValue(g.Key, out var s) ? s : new MaterialSource(SourceKind.Other, "?"))
                { NextBuild = nextIds.Contains(g.Key) ? next!.Title : null })
            .OrderByDescending(r => r.NextBuild != null && !r.Done)
            .ThenBy(r => r.Source.Kind).ThenBy(r => r.Name)
            .ToList();
    }

    /// <summary>The unlocked, not-yet-ready item with the fewest materials short (ties: most XP).</summary>
    public TodoItem? NextBuild =>
        Items.Where(i => i.AvailableNow && !i.Ready && i.Kind != TodoKind.Tool)
            .OrderBy(i => i.Materials.Sum(m => m.Short)).ThenByDescending(i => i.Xp ?? 0)
            .FirstOrDefault();

    /// <summary>Unlocked feed and restraint recipes never crafted (each gives a one-time XP bonus).</summary>
    public List<(ProductRecipe Recipe, string Name, List<TodoMaterial> Materials)> FirstCrafts { get; } = new();

    /// <summary>Total missing materials across everything that can be done at the current rank.</summary>
    public List<TodoMaterial> Shortages =>
        Items.Where(i => i.AvailableNow).SelectMany(i => i.Materials)
            .GroupBy(m => m.PouchId)
            .Select(g => new TodoMaterial(g.Key, g.First().Name, g.First().Have, g.Sum(m => m.Need)))
            .Where(m => m.Short > 0).ToList();
}

/// <summary>
/// What's left to do for the island's next rank, built from game data: XP, the current development
/// objective, building upgrades unlocked now or at the next rank, and sanctuary tools not yet made.
/// </summary>
public static class RankUp
{
    public const int XpPerWorkshopHour = 70;

    /// <summary>
    /// Approximate XP for upgrading a building to a tier, as quoted by levelling guides (Cole Evyx, Zane
    /// Lionhart, oldish22; see docs/rank-up-research.md). The game data doesn't hold these, so tiers no
    /// guide quotes return null rather than a guess.
    /// </summary>
    public static int? UpgradeXp(int tier) => tier switch
    {
        4 => 7_500,
        5 => 12_000,
        _ => null,
    };

    /// <summary>First build of a landmark: one guide reports about 2,400 (others say 5-10k); lowest used.</summary>
    public const int LandmarkXp = 2_400;

    /// <summary>XP per gathering node hit by hand, per the guides (the summit loop is about 100 XP a lap).</summary>
    public const int XpPerGather = 10;

    /// <summary>Approximate XP for completing a vision (the furball's quest), per the guides.</summary>
    public const int VisionXp = 20_000;

    /// <summary>
    /// Whether the island's current objective is a step done by talking to someone (the furball, the
    /// digger, a mammet) rather than an open-ended "develop your hideaway" goal.
    /// </summary>
    public static bool IsQuestObjective(string? objective) =>
        !string.IsNullOrEmpty(objective) &&
        (objective.StartsWith("Speak with", StringComparison.OrdinalIgnoreCase) ||
         objective.StartsWith("Report", StringComparison.OrdinalIgnoreCase) ||
         objective.Contains("report back", StringComparison.OrdinalIgnoreCase) ||
         objective.StartsWith("Investigate", StringComparison.OrdinalIgnoreCase));

    public static RankUpStatus Build(IslandData data, CharacterState ch)
    {
        var s = ch.Island;
        var next = s.Rank + 1;
        var max = s.Rank >= data.MaxRank || (s.Rank < data.ExpToNext.Length && data.ExpToNext[s.Rank] == 0);
        var workshops = s.ActiveWorkshopTiers.Length;
        data.Progress.TryGetValue((uint)s.ProgressRow, out var progress);

        var status = new RankUpStatus
        {
            Rank = s.Rank,
            MaxRank = max,
            Xp = s.Xp,
            XpNeeded = s.Rank < data.ExpToNext.Length ? data.ExpToNext[s.Rank] : 0,
            Vision = progress.Vision ?? string.Empty,
            Objective = progress.Objective ?? string.Empty,
            QuestWaiting = IsQuestObjective(progress.Objective) ? progress.Objective : null,
            FreePlots = Math.Max(0, s.BuildingPlotsOpen - s.BuildingPlotsUsed),
            FreeLandmarkSlots = Math.Max(0, s.LandmarkSlotsOpen - s.LandmarkSlotsUsed),
            XpPerDay = workshops * 24.0 * XpPerWorkshopHour * 5 / 7,
            WorkshopXpThisWeek = (uint)(ch.Season.Agenda.Values
                .Sum(shops => shops.Sum(w => w.Sum(a => a.Hours))) * XpPerWorkshopHour),
        };

        // Building upgrades: the next tier of each built building, if unlocked now or at the next rank.
        AddUpgrade(IslandData.KindCabin, [s.CabinLevel], "Cozy Cabin");
        AddUpgrade(IslandData.KindWorkshop, s.WorkshopLevels, "Workshop");
        AddUpgrade(IslandData.KindGranary, s.GranaryLevels, "Granary");

        // Free building plots: a missing workshop first (more workshop XP every day), then a granary.
        var free = status.FreePlots;
        var builtCounts = new[]
        {
            (Kind: IslandData.KindWorkshop, Have: s.WorkshopLevels.Count(l => l > 0), Max: 4, Label: "workshop"),
            (Kind: IslandData.KindGranary, Have: s.GranaryLevels.Count(l => l > 0), Max: 2, Label: "granary"),
        };
        foreach (var b in builtCounts)
        {
            for (var n = b.Have; n < b.Max && free > 0; n++, free--)
            {
                var tier = data.Buildings.FirstOrDefault(t => t.Kind == b.Kind && t.Level == 1);
                if (tier == null)
                    continue;
                var note = b.Kind == IslandData.KindWorkshop
                    ? $"A free plot is cleared. Another workshop adds {24 * XpPerWorkshopHour:N0} workshop XP a day, plus cowries."
                    : "A free plot is cleared. Another granary runs a second expedition every day.";
                status.Items.Add(new TodoItem($"Build {(n == 0 ? "a" : "another")} {b.Label} ({tier.Name})", tier.RankReq,
                    tier.RankReq <= s.Rank, Mats(tier.Materials, 1), note) { Kind = TodoKind.NewBuilding });
            }
        }

        // Free landmark slots: the landmark not yet standing that the storehouse is closest to covering.
        if (status.FreeLandmarkSlots > 0)
        {
            var options = data.Landmarks
                .Where(l => !l.NeedsUnlock && !s.LandmarkIds.Contains(l.Id) && l.Materials.Length > 0)
                .OrderBy(l => l.Materials.Sum(m => Math.Max(0, m.Amount - s.Stock.GetValueOrDefault(m.PouchId))))
                .Take(status.FreeLandmarkSlots).ToList();
            foreach (var l in options)
                status.Items.Add(new TodoItem($"Build a landmark: {l.Name}", s.Rank, true, Mats(l.Materials, 1),
                    "A landmark slot is free. Landmarks raise the groove cap. This is the one your storehouse is closest to covering; any landmark you haven't built works.")
                    { Kind = TodoKind.Landmark, Xp = LandmarkXp });
        }

        // First crafts: unlocked feed/restraint recipes not yet crafted.
        foreach (var r in data.ProductRecipes.Where(r => s.UnlockedRecipes.Contains(r.RecipeId) && !ch.CraftedRecipes.Contains(r.RecipeId)))
            status.FirstCrafts.Add((r, data.Pouch(r.ProductPouchId), Mats(r.Materials, 1)));

        // Sanctuary tools whose recipe is unlocked but which haven't been made yet.
        foreach (var tool in data.Tools.Where(t => s.UnlockedRecipes.Contains(t.RecipeId) && !s.OwnedTools.Contains(t.KeyItemId)
                                                    && !ch.CraftedRecipes.Contains(t.RecipeId)))
            status.Items.Add(new TodoItem($"Craft {tool.Name}", s.Rank, true, Mats(tool.Materials, 1)) { Kind = TodoKind.Tool, RecipeId = tool.RecipeId });

        return status;

        void AddUpgrade(int kind, int[] levels, string label)
        {
            foreach (var group in levels.Where(l => l > 0).GroupBy(l => l))
            {
                var tier = data.Buildings.FirstOrDefault(b => b.Kind == kind && b.Level == group.Key + 1);
                if (tier == null || tier.RankReq > next)
                    continue;
                var count = group.Count();
                var title = count > 1 ? $"Upgrade {count}× {label} to {tier.Name}" : $"Upgrade to {tier.Name}";
                var xp = UpgradeXp(tier.Level);
                status.Items.Add(new TodoItem(title, tier.RankReq, tier.RankReq <= s.Rank, Mats(tier.Materials, count))
                    { Kind = TodoKind.Upgrade, Xp = xp * count });
            }
        }

        List<TodoMaterial> Mats(IEnumerable<Material> mats, int times) =>
            mats.Select(m => new TodoMaterial(m.PouchId, data.Pouch(m.PouchId), s.Stock.GetValueOrDefault(m.PouchId), m.Amount * times))
                .ToList();
    }

    /// <summary>
    /// When the island should reach the next rank from workshop XP alone, walking the actual queue:
    /// crafts set in the agenda (each gives 70 XP per craft hour when it finishes), the active plan
    /// for days not set yet, then the full-schedule average after next week.
    /// </summary>
    public static RankEstimate? EstimateFromQueue(IslandData data, CharacterState ch, RankUpStatus status,
        WeekPlan? thisWeek, WeekPlan? nextWeek, DateTime now, IEnumerable<(DateTime When, int Xp)>? extra = null)
    {
        if (status.MaxRank || status.XpNeeded == 0)
            return null;
        var left = (double)status.XpNeeded - status.Xp;
        if (left <= 0)
            return new RankEstimate(now, 0, 0, false, 0);

        var workshops = Math.Max(1, ch.Island.WorkshopsInUse > 0 ? ch.Island.WorkshopsInUse : ch.Island.ActiveWorkshopTiers.Length);
        var today = IslandTime.DayStart(now);
        var events = new List<(DateTime When, int Xp)>();
        int agendaDays = 0, planDays = 0;

        void AddWeek(DateTime weekStart, WeekPlan? plan)
        {
            for (var c = 0; c < 7; c++)
            {
                var day = weekStart.AddDays(c);
                if (day < today)
                    continue;
                if (ch.AgendaByDay.TryGetValue(day, out var shops))
                {
                    agendaDays++;
                    foreach (var craft in shops.SelectMany(w => w))
                    {
                        var done = day.AddHours(craft.StartHour + craft.Hours);
                        if (done > now)
                            events.Add((done, craft.Hours * XpPerWorkshopHour));
                    }
                }
                else if (day > today && plan?.Days.FirstOrDefault(d => d.Cycle == c + 1) is { Rest: false } planned)
                {
                    planDays++;
                    for (var i = 0; i < workshops; i++)
                    {
                        var hour = 0;
                        foreach (var id in SquawkbotImport.ScheduleFor(planned.Main, planned.Fourth, i, workshops))
                        {
                            if (!data.Crafts.TryGetValue(id, out var craft))
                                continue;
                            hour += craft.Hours;
                            events.Add((day.AddHours(hour), craft.Hours * XpPerWorkshopHour));
                        }
                    }
                }
            }
        }

        if (extra != null)
            events.AddRange(extra);

        var weekStart = IslandTime.WeekStart(now);
        AddWeek(weekStart, thisWeek);
        AddWeek(weekStart.AddDays(7), nextWeek);

        var reset = IslandTime.NextDayStart(now);
        var beforeReset = events.Where(e => e.When <= reset).Sum(e => e.Xp);

        var queued = 0;
        foreach (var (when, xp) in events.OrderBy(e => e.When))
        {
            queued += xp;
            if (queued >= left)
                return new RankEstimate(when, agendaDays, planDays, false, queued) { XpBeforeReset = beforeReset, XpLeft = (int)left };
        }

        // Not enough queued: carry on at the full-schedule average after the end of next week.
        if (status.XpPerDay <= 0)
            return null;
        var end = weekStart.AddDays(14);
        return new RankEstimate(end.AddDays((left - queued) / status.XpPerDay), agendaDays, planDays, true, queued)
            { XpBeforeReset = beforeReset, XpLeft = (int)left };
    }
}

/// <summary>Estimated rank-up time and what it was based on.</summary>
public sealed record RankEstimate(DateTime WhenUtc, int AgendaDays, int PlanDays, bool Extrapolated, int QueuedXp)
{
    /// <summary>XP still needed when the estimate was made.</summary>
    public int XpLeft { get; init; }

    /// <summary>Workshop XP queued to land before the next island reset (08:00 UTC).</summary>
    public int XpBeforeReset { get; init; }

    /// <summary>Gathering nodes to rank up right now, ignoring the workshops.</summary>
    public int NodesNow => (XpLeft + RankUp.XpPerGather - 1) / RankUp.XpPerGather;

    /// <summary>Gathering nodes to rank up before the next reset, with the workshops' queued XP.</summary>
    public int NodesBeforeReset => Math.Max(0, (XpLeft - XpBeforeReset + RankUp.XpPerGather - 1) / RankUp.XpPerGather);
}
