using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace IslandMammet;

public enum Chore
{
    Pasture,
    Cropland,
    Granary,
    WorkshopCheck,
    WorkshopNextWeek,
}

/// <summary>What the plugin last saw for one chore.</summary>
public class ChoreState
{
    /// <summary>When the game data was last read for this chore (UTC).</summary>
    public DateTime LastSeenUtc { get; set; }

    /// <summary>Whether the chore was complete at <see cref="LastSeenUtc"/>.</summary>
    public bool Ok { get; set; }

    /// <summary>Human-readable explanation of the last reading.</summary>
    public string Detail { get; set; } = "Not seen yet - visit your island.";

    /// <summary>A few words for the reminder overlay, e.g. "3 to collect".</summary>
    public string Short { get; set; } = string.Empty;

    /// <summary>Set when the user ticks the chore off by hand.</summary>
    public DateTime? ManualDoneUtc { get; set; }
}

public class CharacterState
{
    public string Name { get; set; } = string.Empty;
    public Dictionary<Chore, ChoreState> Chores { get; set; } = new();

    /// <summary>
    /// Island days (the UTC date of the day's 08:00 start) whose workshop agenda has been seen
    /// fully scheduled, or marked as a rest day. Used for the next-week check.
    /// </summary>
    public HashSet<DateTime> ScheduledDays { get; set; } = new();

    /// <summary>
    /// Crafts last seen in the agenda for each island day (this week and next), by the day's 08:00 UTC
    /// start. A rest day is an empty list. Used to total materials the way the game's allocation does.
    /// </summary>
    public Dictionary<DateTime, List<List<AgendaCraft>>> AgendaByDay { get; set; } = new();

    /// <summary>
    /// Island recipes (MJIRecipe rows) crafted at least once: seen in the storehouse, or ticked by hand.
    /// The game doesn't expose this, and the first craft of each gives a one-time XP bonus.
    /// </summary>
    public HashSet<uint> CraftedRecipes { get; set; } = new();

    /// <summary>Latest island stats read from the game (rank, XP, buildings, stock, …).</summary>
    public IslandSnapshot Island { get; set; } = new();

    /// <summary>This season's supply observations and agendas, for the workshop solver.</summary>
    public SeasonLog Season { get; set; } = new();

    /// <summary>Squawkbot posts imported as plans, by season start (Tuesday 08:00 UTC).</summary>
    public Dictionary<DateTime, ImportedWeek> ImportedPlans { get; set; } = new();

    /// <summary>
    /// Rest days set in game for this week and next, by the day's 08:00 UTC start. Empty until the
    /// agenda has been opened.
    /// </summary>
    public HashSet<DateTime> GameRestDays { get; set; } = new();

    public ChoreState Get(Chore chore)
    {
        if (!Chores.TryGetValue(chore, out var s))
            Chores[chore] = s = new ChoreState();
        return s;
    }
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public bool TrackPasture { get; set; } = true;
    public bool TrackCropland { get; set; } = true;
    public bool TrackGranary { get; set; } = true;
    public bool TrackWorkshopCheck { get; set; } = true;
    public bool TrackWorkshopNextWeek { get; set; } = true;

    /// <summary>Treat empty cropland plots as incomplete.</summary>
    public bool RequireAllPlotsPlanted { get; set; } = true;

    /// <summary>Start nagging about next week's agenda from this cycle (1 = Tuesday ... 7 = Monday).</summary>
    public int NextWeekReminderFromCycle { get; set; } = 1;

    // Reminder overlay (small always-on-top window, like Accountant's timers).
    public bool ShowOverlay { get; set; } = true;
    public bool OverlayOnlyWhenOpen { get; set; } = true;
    public bool OverlayShowDone { get; set; } = false;
    public bool OverlayLocked { get; set; } = false;
    public float OverlayOpacity { get; set; } = 0.6f;
    public bool HideInDuty { get; set; } = true;
    public bool HideInCombat { get; set; } = true;
    public bool HideInCutscene { get; set; } = true;

    public bool ShowServerInfoBar { get; set; } = true;

    // Workshop solver.
    public bool LimitPlansToStock { get; set; } = true;

    /// <summary>Plan around the rest days already set in game instead of picking the weakest days.</summary>
    public bool FollowGameRestDays { get; set; } = true;

    /// <summary>Use an imported Squawkbot plan instead of the solver's when one exists for that week.</summary>
    public bool PreferImportedPlan { get; set; } = true;
    public HashSet<uint> ExcludedCrafts { get; set; } = new();
    public bool OverlayShowPlanCheck { get; set; } = true;

    // Rank-up list.
    public bool OverlayShowRankShortage { get; set; } = false;

    /// <summary>Overlay: upgrades, buildings, landmarks or tools that can be built now from the storehouse.</summary>
    public bool OverlayShowBuildReady { get; set; } = true;

    /// <summary>Overlay: an island quest is waiting (speak with the furball, etc.).</summary>
    public bool OverlayShowIslandQuest { get; set; } = true;

    /// <summary>Overlay: a cleared building plot or landmark slot is empty.</summary>
    public bool OverlayShowFreeSlots { get; set; } = true;

    // "Needed" materials list and its widget (like ReSanctuary's todo list).
    public bool NeededIncludeNextRank { get; set; } = true;
    public bool NeededHideDone { get; set; } = false;
    public bool ShowNeededWidget { get; set; } = true;
    public bool NeededWidgetOnlyOnIsland { get; set; } = true;
    public bool NeededWidgetLocked { get; set; } = false;

    /// <summary>Show the Island Mammet panel beside the in-game workshop agenda.</summary>
    public bool ShowAgendaWidget { get; set; } = true;

    // Workshop plan materials list and widget.
    public bool ShowPlanMaterialsWidget { get; set; } = true;
    public bool PlanMaterialsOnlyOnIsland { get; set; } = true;
    public bool PlanMaterialsWidgetLocked { get; set; } = false;
    public bool PlanMaterialsThisWeek { get; set; } = true;
    public bool PlanMaterialsNextWeek { get; set; } = true;

    // Writing plans into the in-game agenda (off until the user turns it on).
    public bool AllowAgendaWrites { get; set; } = false;

    public Dictionary<ulong, CharacterState> Characters { get; set; } = new();

    public bool IsTracked(Chore chore) => chore switch
    {
        Chore.Pasture => TrackPasture,
        Chore.Cropland => TrackCropland,
        Chore.Granary => TrackGranary,
        Chore.WorkshopCheck => TrackWorkshopCheck,
        Chore.WorkshopNextWeek => TrackWorkshopNextWeek,
        _ => false,
    };

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
