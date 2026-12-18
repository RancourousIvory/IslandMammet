using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace IslandMammet;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IDtrBar DtrBar { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;

    private const string Command = "/island";
    private const string LongCommand = "/islandmammet"; // in case another plugin takes the short one

    public static readonly Chore[] AllChores =
        [Chore.Pasture, Chore.Cropland, Chore.Granary, Chore.WorkshopCheck, Chore.WorkshopNextWeek];

    public Configuration Config { get; }
    public Tracker Tracker { get; }
    public IslandData Data { get; }
    public Planner Planner { get; }
    public AgendaWriter AgendaWriter { get; }
    private bool replanRequested;

    private readonly WindowSystem windows = new("IslandMammet");
    private readonly MainWindow mainWindow;
    private readonly ReminderWindow reminderWindow;
    private readonly IDtrBarEntry dtrEntry;

    private DateTime lastRead = DateTime.MinValue;
    private DateTime lastSave = DateTime.MinValue;
    private DateTime lastSaveCheck = DateTime.MinValue;
    private bool wasOnIsland;
    private bool dirty;

    public Plugin()
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Data = new IslandData(new DalamudSheets(DataManager));
        Tracker = new Tracker(this);
        Planner = new Planner(this);
        AgendaWriter = new AgendaWriter(this);

        mainWindow = new MainWindow(this);
        reminderWindow = new ReminderWindow(this, mainWindow);
        windows.AddWindow(mainWindow);
        windows.AddWindow(reminderWindow);
        windows.AddWindow(new AgendaWidget(this));
        windows.AddWindow(new MaterialsWidget(this, "Needed", "Needed for rank-up", new System.Numerics.Vector2(80, 520),
            NeededRows, c => c.ShowNeededWidget, c => c.NeededWidgetOnlyOnIsland, c => c.NeededWidgetLocked));
        windows.AddWindow(new MaterialsWidget(this, "PlanMaterials", "Workshop materials", new System.Numerics.Vector2(320, 520),
            PlanMaterialRows, c => c.ShowPlanMaterialsWidget, c => c.PlanMaterialsOnlyOnIsland, c => c.PlanMaterialsWidgetLocked));

        CommandManager.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the island chores checklist. '/island check' brings back a dismissed reminder window.",
        });

        CommandManager.AddHandler(LongCommand, new CommandInfo(OnCommand) { HelpMessage = "Same as /island." });

        dtrEntry = DtrBar.Get("Island Mammet");
        dtrEntry.OnClick = _ => mainWindow.Toggle();

        PluginInterface.UiBuilder.Draw += windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += mainWindow.OpenSettings;
        Framework.Update += OnUpdate;
    }

    public void Dispose()
    {
        Framework.Update -= OnUpdate;
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= mainWindow.OpenSettings;
        CommandManager.RemoveHandler(Command);
        CommandManager.RemoveHandler(LongCommand);
        dtrEntry.Remove();
        windows.RemoveAllWindows();
        if (dirty) Config.Save();
    }

    /// <summary>The logged-in character's saved state, or null at the title screen.</summary>
    public CharacterState? Character
    {
        get
        {
            var id = PlayerState.ContentId;
            if (id == 0)
                return null;
            if (!Config.Characters.TryGetValue(id, out var ch))
                Config.Characters[id] = ch = new CharacterState();
            var name = PlayerState.CharacterName;
            if (!string.IsNullOrEmpty(name) && ch.Name != name)
                ch.Name = name;
            return ch;
        }
    }

    // --------------------------------------------------------------- status

    /// <summary>Is the next-week workshop check due yet this week?</summary>
    public bool IsDue(Chore chore, DateTime now) =>
        chore != Chore.WorkshopNextWeek || IslandTime.CycleNumber(now) >= Config.NextWeekReminderFromCycle;

    public bool IsDone(CharacterState ch, Chore chore, DateTime now)
    {
        var s = ch.Get(chore);
        if (chore == Chore.WorkshopNextWeek)
        {
            if (s.ManualDoneUtc >= IslandTime.WeekStart(now))
                return true;
            Tracker.UpdateNextWeek(ch, now);
            return s.Ok;
        }

        var dayStart = IslandTime.DayStart(now);
        return s.ManualDoneUtc >= dayStart || (s.Ok && s.LastSeenUtc >= dayStart);
    }

    public string Explain(CharacterState ch, Chore chore, DateTime now)
    {
        var s = ch.Get(chore);
        if (chore != Chore.WorkshopNextWeek && s.LastSeenUtc < IslandTime.DayStart(now) && s.LastSeenUtc != default)
            return "Not checked since today's island reset.";
        return s.Detail;
    }

    // The overlay and the info bar ask for these every frame; work them out twice a second.
    private static readonly TimeSpan StatusCacheTime = TimeSpan.FromMilliseconds(500);
    private List<Chore>? openCache;
    private DateTime openCacheTime;
    private List<(string Label, string Status, string Tooltip)>? warningsCache;
    private DateTime warningsCacheTime;

    public List<Chore> OpenChores(CharacterState ch, DateTime now)
    {
        if (openCache == null || now - openCacheTime >= StatusCacheTime)
        {
            openCache = AllChores.Where(c => Config.IsTracked(c) && IsDue(c, now) && !IsDone(ch, c, now)).ToList();
            openCacheTime = now;
        }
        return openCache;
    }

    /// <summary>Makes cached statuses refresh on next use (a chore was ticked, settings changed, another character).</summary>
    public void ClearCaches()
    {
        openCache = null;
        warningsCache = null;
        neededCache = null;
        planMaterialsCache = null;
        rankCache = null;
    }

    public static string Label(Chore chore) => chore switch
    {
        Chore.Pasture => "Pasture",
        Chore.Cropland => "Cropland",
        Chore.Granary => "Granary expeditions",
        Chore.WorkshopCheck => "Workshop agenda (daily look)",
        Chore.WorkshopNextWeek => "Workshop: next week scheduled",
        _ => chore.ToString(),
    };

    public void MarkDone(Chore chore, bool done)
    {
        var ch = Character;
        if (ch == null) return;
        ch.Get(chore).ManualDoneUtc = done ? DateTime.UtcNow : null;
        ClearCaches();
        Save();
    }

    private void Save()
    {
        Config.Save();
        lastSave = DateTime.UtcNow;
        dirty = false;
        if (Config.Characters.TryGetValue(characterId, out var ch))
            savedState = StateKey(ch);
    }

    // ------------------------------------------------------------ main loop

    private ulong characterId;
    private string savedState = string.Empty;

    /// <summary>
    /// What matters in the saved state, without the "last seen" times that change on every read. The
    /// config is only written when this changes (or every few minutes, to keep those times).
    /// </summary>
    private static string StateKey(CharacterState ch)
    {
        var s = ch.Island;
        var h = new HashCode();
        foreach (var (pouch, n) in s.Stock) { h.Add(pouch); h.Add(n); }
        foreach (var (day, shops) in ch.AgendaByDay)
        {
            h.Add(day);
            foreach (var craft in shops.SelectMany(w => w)) h.Add(craft);
        }
        foreach (var d in ch.GameRestDays) h.Add(d);
        foreach (var hour in ch.Season.SupplyReadHour) h.Add(hour);
        return string.Join("|", h.ToHashCode(), s.Rank, s.Xp, s.ProgressRow, s.Groove, s.CurrentPopularity, s.NextPopularity, s.PopularityWeek.Ticks,
            string.Join(",", s.WorkshopLevels), string.Join(",", s.GranaryLevels), s.LandmarkCount, s.UnderConstruction, s.WorkshopsInUse,
            s.OwnedTools.Count, s.UnlockedRecipes.Count, ch.CraftedRecipes.Count, ch.ScheduledDays.Count,
            string.Join(",", ch.Chores.Select(c => $"{c.Key}{c.Value.Ok}{c.Value.Short}")));
    }

    /// <summary>Logged out or switched character: save the old one and drop everything that belonged to them.</summary>
    private void CharacterChanged(ulong id)
    {
        if (dirty)
            Save();
        characterId = id;
        savedState = string.Empty;
        Tracker.StopScan();
        AgendaWriter.Cancel();
        AgendaWriter.Log.Clear();
        Planner.Reset();
        ClearCaches();
        reminderWindow.DismissedForDay = null;
        wasOnIsland = false;
    }

    private void OnUpdate(IFramework framework)
    {
        var ch = ClientState.IsLoggedIn ? Character : null;
        var id = ch == null ? 0 : PlayerState.ContentId;
        if (id != characterId)
            CharacterChanged(id);
        if (ch == null)
        {
            dtrEntry.Shown = false;
            return;
        }

        var now = DateTime.UtcNow;

        try
        {
            AgendaWriter.Step();
        }
        catch (Exception e)
        {
            Log.Error(e, "Agenda writer failed");
            AgendaWriter.Cancel();
        }

        // The agenda scan needs per-frame stepping; everything else runs twice a second.
        if (Tracker.IsScanning || (now - lastRead).TotalMilliseconds >= 500)
        {
            lastRead = now;
            try
            {
                // Off the island with the agenda closed nothing is read, so there's nothing new to save.
                if (Tracker.Update(ch, now))
                    dirty = true;
            }
            catch (Exception e)
            {
                Log.Error(e, "Failed to read island state");
            }
        }

        // Leaving the island with chores still open brings a dismissed overlay back.
        var onIsland = Tracker.IsOnIsland;
        var leftIsland = wasOnIsland && !onIsland;
        if (leftIsland)
            reminderWindow.DismissedForDay = null;
        wasOnIsland = onIsland;

        UpdateDtr(OpenChores(ch, now));

        Planner.Update(ch, now, replanRequested);
        replanRequested = false;

        if (dirty && (leftIsland || (now - lastSaveCheck).TotalSeconds >= 30))
        {
            lastSaveCheck = now;
            if (leftIsland || (now - lastSave).TotalMinutes >= 5 || StateKey(ch) != savedState)
                Save();
        }
    }

    public void RequestReplan() => replanRequested = true;

    private List<NeededRow>? neededCache;
    private DateTime neededCacheTime;

    /// <summary>Rank-up materials still to collect (cached for a second; drawn every frame).</summary>
    public List<NeededRow> NeededRows(CharacterState ch)
    {
        var now = DateTime.UtcNow;
        if (neededCache == null || (now - neededCacheTime).TotalSeconds >= 1)
        {
            neededCache = RankUp.Build(Data, ch).Needed(Data, Config.NeededIncludeNextRank);
            neededCacheTime = now;
        }
        return neededCache;
    }

    private List<NeededRow>? planMaterialsCache;
    private DateTime planMaterialsCacheTime;

    /// <summary>
    /// Materials still to be used this week (from today) and/or next week, per settings, totalled like
    /// the game's material allocation: days already set in the agenda count the crafts actually set
    /// there (today only crafts not yet started); days not set yet count the plan's crafts.
    /// </summary>
    public List<NeededRow> PlanMaterialRows(CharacterState ch)
    {
        var now = DateTime.UtcNow;
        if (planMaterialsCache != null && (now - planMaterialsCacheTime).TotalSeconds < 1)
            return planMaterialsCache;

        var totals = new Dictionary<uint, int>();
        PlanMaterialDaysFromAgenda = 0;
        PlanMaterialDaysFromPlan = 0;
        var workshops = Math.Max(1, ch.Island.WorkshopsInUse > 0 ? ch.Island.WorkshopsInUse : ch.Island.ActiveWorkshopTiers.Length);
        var today = IslandTime.DayStart(now);
        var hourNow = (now - today).TotalHours;

        void Add(uint craftId)
        {
            if (!Data.Crafts.TryGetValue(craftId, out var craft))
                return;
            foreach (var m in craft.Materials)
                totals[m.PouchId] = totals.GetValueOrDefault(m.PouchId) + m.Amount;
        }

        void AddWeek(DateTime weekStart, WeekPlan? plan, bool fromToday)
        {
            for (var c = 0; c < 7; c++)
            {
                var day = weekStart.AddDays(c);
                if (fromToday && day < today)
                    continue;
                if (ch.AgendaByDay.TryGetValue(day, out var shops))
                {
                    PlanMaterialDaysFromAgenda++;
                    foreach (var craft in shops.SelectMany(w => w))
                        if (day > today || craft.StartHour > hourNow) // materials are taken when a craft starts
                            Add(craft.CraftId);
                }
                else if (day > today && plan?.Days.FirstOrDefault(d => d.Cycle == c + 1) is { Rest: false } planned)
                {
                    PlanMaterialDaysFromPlan++;
                    for (var i = 0; i < workshops; i++)
                        foreach (var id in SquawkbotImport.ScheduleFor(planned.Main, planned.Fourth, i, workshops))
                            Add(id);
                }
            }
        }

        if (Config.PlanMaterialsThisWeek)
            AddWeek(IslandTime.WeekStart(now), Planner.ThisWeek, true);
        if (Config.PlanMaterialsNextWeek)
            AddWeek(IslandTime.NextWeekStart(now), Planner.NextWeek, false);

        planMaterialsCache = MaterialRows(ch, totals);
        planMaterialsCacheTime = now;
        return planMaterialsCache;
    }

    /// <summary>How many days the last materials total took from the agenda vs. from the plan.</summary>
    public int PlanMaterialDaysFromAgenda { get; private set; }
    public int PlanMaterialDaysFromPlan { get; private set; }

    /// <summary>Turns material totals into have/need rows with sources.</summary>
    public List<NeededRow> MaterialRows(CharacterState ch, Dictionary<uint, int> totals) =>
        totals.Select(m => new NeededRow(m.Key, Data.Pouch(m.Key), ch.Island.Stock.GetValueOrDefault(m.Key), m.Value,
                Data.Sources.TryGetValue(m.Key, out var s) ? s : new MaterialSource(SourceKind.Other, "?")))
            .OrderBy(r => r.Source.Kind).ThenBy(r => r.Name)
            .ToList();

    /// <summary>Opens the island map with a flag on a gathering spot.</summary>
    public void FlagOnMap(MaterialSource source)
    {
        if (!source.HasLocation || Data.IslandMap == 0)
            return;
        var link = new Dalamud.Game.Text.SeStringHandling.Payloads.MapLinkPayload(
            IslandData.IslandTerritory, Data.IslandMap, source.X, source.Y);
        GameGui.OpenMapWithMapLink(link);
    }

    /// <summary>
    /// Whether the agenda seen for this plan day matches the plan: true/false, or null if that cycle's
    /// agenda hasn't been seen.
    /// </summary>
    public bool? AgendaMatches(CharacterState ch, DayPlan day)
    {
        if (day.Rest)
            return ch.Season.RestCycles.Contains(day.Cycle) ? true : ch.Season.Agenda.ContainsKey(day.Cycle) ? false : null;
        if (!ch.Season.Agenda.TryGetValue(day.Cycle, out var shops) || shops.Count == 0)
            return null;
        for (var i = 0; i < shops.Count; i++)
        {
            var expected = SquawkbotImport.ScheduleFor(day.Main, day.Fourth, i, shops.Count);
            if (!shops[i].Select(a => a.CraftId).SequenceEqual(expected))
                return false;
        }
        return true;
    }

    private RankUpStatus? rankCache;
    private DateTime rankCacheTime;

    /// <summary>Rank-up status, rebuilt at most once a second (the overlay asks every frame).</summary>
    public RankUpStatus RankStatus(CharacterState ch)
    {
        var now = DateTime.UtcNow;
        if (rankCache == null || (now - rankCacheTime).TotalSeconds >= 1)
        {
            rankCache = RankUp.Build(Data, ch);
            rankCacheTime = now;
        }
        return rankCache;
    }

    /// <summary>Extra lines for the reminder window beyond the daily chores.</summary>
    public List<(string Label, string Status, string Tooltip)> Warnings(CharacterState ch, DateTime now)
    {
        if (warningsCache == null || now - warningsCacheTime >= StatusCacheTime)
        {
            warningsCache = BuildWarnings(ch, now);
            warningsCacheTime = now;
        }
        return warningsCache;
    }

    private List<(string Label, string Status, string Tooltip)> BuildWarnings(CharacterState ch, DateTime now)
    {
        var list = new List<(string, string, string)>();
        var nl = Environment.NewLine;
        var rank = ch.Island.SeenUtc == default ? null : RankStatus(ch);

        if (rank != null && Config.OverlayShowIslandQuest && rank.QuestWaiting is { } quest)
            list.Add(("Island quest", "waiting",
                $"{rank.Vision}: {quest}{nl}{nl}Island quests give large XP chunks (a finished vision is about {RankUp.VisionXp:N0}) and clear new land."));

        if (rank != null && Config.OverlayShowBuildReady && rank.ReadyNow.Count > 0)
        {
            var ready = rank.ReadyNow;
            var xp = rank.ReadyXp;
            var status = xp > 0 ? $"{ready.Count} · ≈{xp:N0} XP" : $"{ready.Count} item(s)";
            var tip = string.Join(nl, ready.Select(i => $"• {i.Title}{(i.Xp is { } x ? $"  (≈{x:N0} XP)" : "")}"));
            if (ch.Island.UnderConstruction > 0)
                tip += $"{nl}{nl}Something is under construction now; start these when it finishes.";
            tip += $"{nl}{nl}Building takes 11–12 hours, so start as soon as you can.";
            list.Add(("Ready to build", status, tip));
        }

        if (rank != null && Config.OverlayShowFreeSlots && (rank.FreePlots > 0 || rank.FreeLandmarkSlots > 0))
        {
            var parts = new List<string>();
            if (rank.FreePlots > 0) parts.Add($"{rank.FreePlots} plot{(rank.FreePlots > 1 ? "s" : "")}");
            if (rank.FreeLandmarkSlots > 0) parts.Add($"{rank.FreeLandmarkSlots} landmark slot{(rank.FreeLandmarkSlots > 1 ? "s" : "")}");
            var tip = new List<string>();
            if (rank.FreePlots > 0)
                tip.Add(ch.Island.WorkshopLevels.Count(l => l > 0) < 4
                    ? $"A cleared building plot is empty. A 4th workshop adds {24 * RankUp.XpPerWorkshopHour:N0} XP a day for good."
                    : "A cleared building plot is empty.");
            if (rank.FreeLandmarkSlots > 0)
                tip.Add($"A landmark slot is empty. Landmarks raise the groove cap ({Data.GrooveCapFor(ch.Island.LandmarkCount)} now → {Data.GrooveCapFor(ch.Island.LandmarkCount + 1)}) and the first build of each gives XP.");
            list.Add(("Empty slot", string.Join(", ", parts), string.Join(nl, tip) + $"{nl}See the Rank up tab for materials."));
        }
        if (Config.OverlayShowPlanCheck && Planner.ThisWeek is { } plan)
        {
            var tomorrow = plan.Days.FirstOrDefault(d => d.Cycle == IslandTime.CycleNumber(now) + 1);
            if (tomorrow != null && AgendaMatches(ch, tomorrow) == false)
                list.Add(("Tomorrow's agenda", "differs from plan",
                    $"Cycle {tomorrow.Cycle}'s agenda doesn't match the Island Mammet plan. Open the Workshop plan tab to compare."));
        }

        if (Config.OverlayShowRankShortage && ch.Island.SeenUtc != default)
        {
            var shortages = RankStatus(ch).Shortages;
            if (shortages.Count > 0)
                list.Add(("Rank-up", $"{shortages.Count} material(s) short",
                    string.Join(Environment.NewLine, shortages.Select(m => $"{m.Name}: {m.Have} / {m.Need}"))));
        }
        return list;
    }

    private (string Text, string Tooltip) shownDtr;

    private void UpdateDtr(List<Chore> open)
    {
        dtrEntry.Shown = Config.ShowServerInfoBar;
        if (!Config.ShowServerInfoBar)
            return;

        var tracked = AllChores.Count(c => Config.IsTracked(c));
        var done = tracked - open.Count;
        var text = open.Count == 0 ? "Island ✓" : $"Island {done}/{tracked}";
        var tooltip = open.Count == 0
            ? "Island chores done"
            : "Open: " + string.Join(", ", open.Select(Label));
        if ((text, tooltip) == shownDtr)
            return;
        shownDtr = (text, tooltip);
        dtrEntry.Text = text;
        dtrEntry.Tooltip = tooltip;
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("check", StringComparison.OrdinalIgnoreCase))
        {
            // Bring the reminder overlay back if it was dismissed.
            reminderWindow.DismissedForDay = null;
            return;
        }

        mainWindow.Toggle();
    }
}
