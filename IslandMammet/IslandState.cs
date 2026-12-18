using System;
using System.Collections.Generic;
using System.Linq;

namespace IslandMammet;

public class IslandSnapshot
{
    public DateTime SeenUtc { get; set; }
    public int Rank { get; set; }
    public uint Xp { get; set; }
    public int ProgressRow { get; set; }
    public int CabinLevel { get; set; }
    public int[] WorkshopLevels { get; set; } = [];
    public int[] GranaryLevels { get; set; } = [];

    /// <summary>True when building levels came from the plot list rather than IslandState.</summary>
    public bool BuildingsFromPlots { get; set; }

    /// <summary>Most workshops seen scheduled on one day in the agenda (0 = not seen yet).</summary>
    public int WorkshopsInUse { get; set; }

    /// <summary>Tiers of the workshops actually used (built ones, limited to <see cref="WorkshopsInUse"/>).</summary>
    public int[] ActiveWorkshopTiers
    {
        get
        {
            var built = WorkshopLevels.Where(l => l > 0).ToArray();
            return WorkshopsInUse > 0 && WorkshopsInUse < built.Length ? built[..WorkshopsInUse] : built;
        }
    }
    public int LandmarkCount { get; set; }

    /// <summary>Landmark ids standing or under construction.</summary>
    public List<uint> LandmarkIds { get; set; } = new();

    /// <summary>Village development level (which plots and landmark slots are cleared).</summary>
    public int VillageLevel { get; set; } = -1;

    /// <summary>Building plots (cabin excluded) cleared / with something on them (incl. under construction).</summary>
    public int BuildingPlotsOpen { get; set; }
    public int BuildingPlotsUsed { get; set; }

    /// <summary>Landmark slots cleared / with a landmark (incl. under construction).</summary>
    public int LandmarkSlotsOpen { get; set; }
    public int LandmarkSlotsUsed { get; set; }

    /// <summary>Buildings or landmarks currently under construction.</summary>
    public int UnderConstruction { get; set; }
    public int Groove { get; set; }
    public int CurrentPopularity { get; set; } = -1;
    public int NextPopularity { get; set; } = -1;

    /// <summary>Start of the island week the two popularity rows were read in.</summary>
    public DateTime PopularityWeek { get; set; }

    /// <summary>
    /// Popularity rows for the week containing <paramref name="now"/> and the one after, or -1 when
    /// not known. After a weekly reset, last week's "next" row is this week's.
    /// </summary>
    public (int This, int Next) PopularityAt(DateTime now)
    {
        var week = IslandTime.WeekStart(now);
        return PopularityWeek == week ? (CurrentPopularity, NextPopularity)
            : PopularityWeek == week.AddDays(-7) ? (NextPopularity, -1)
            : (-1, -1);
    }

    /// <summary>MJIItemPouch row → count in the island storehouse.</summary>
    public Dictionary<uint, int> Stock { get; set; } = new();
    public DateTime StockSeenUtc { get; set; }

    /// <summary>Tool key items already obtained.</summary>
    public HashSet<uint> OwnedTools { get; set; } = new();

    /// <summary>Sanctuary crafting log recipes (MJIRecipe rows) that are unlocked.</summary>
    public HashSet<uint> UnlockedRecipes { get; set; } = new();
}

/// <summary>One craft as scheduled in a workshop's agenda.</summary>
public record AgendaCraft(uint CraftId, int StartHour, int Hours, bool Efficient);

/// <summary>What the plugin has learned about one island season (Tuesday to Monday).</summary>
public class SeasonLog
{
    public DateTime WeekStart { get; set; }

    /// <summary>
    /// Craft id → per cycle (index 0 = cycle 1) the raw supply byte seen at the start of that cycle
    /// (high nibble = supply tier, low nibble = demand shift), or -1 when not seen.
    /// </summary>
    public Dictionary<uint, int[]> Supply { get; set; } = new();

    /// <summary>Hour of the island day at which each cycle's supply was read (index 0 = cycle 1).</summary>
    public int[] SupplyReadHour { get; set; } = [-1, -1, -1, -1, -1, -1, -1];

    /// <summary>Cycle (1-7) → workshops → crafts, as last seen in the agenda.</summary>
    public Dictionary<int, List<List<AgendaCraft>>> Agenda { get; set; } = new();

    /// <summary>Cycles (1-7) seen marked as rest days.</summary>
    public HashSet<int> RestCycles { get; set; } = new();

    public int[] SupplyFor(uint craftId)
    {
        if (!Supply.TryGetValue(craftId, out var arr))
            Supply[craftId] = arr = [-1, -1, -1, -1, -1, -1, -1];
        return arr;
    }
}
