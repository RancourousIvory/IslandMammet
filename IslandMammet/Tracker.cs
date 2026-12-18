using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.MJI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace IslandMammet;

/// <summary>
/// Reads Island Sanctuary state straight from game memory while the player is on the island
/// (the game only loads pasture/cropland/granary data there) and records it per character.
/// </summary>
public sealed unsafe class Tracker
{
    private readonly Plugin plugin;

    // Workshop "scan next week" state machine.
    private readonly Queue<int> scanQueue = new();
    private readonly List<int> scanRetry = new();
    private int scanTarget = -1;
    private long scanStart;
    private long scanReadySince;
    private int scanReadyFrames;
    private bool scanSettled;
    private int scanRecorded = -1;
    private int scanRestoreCycle = -1;
    private bool scanRetried;

    private const int ShortestCraftHours = 4;

    private const int ScanSettleFrames = 10;   // agenda must report ready this many frames in a row
    private const int ScanSettleMs = 150;      // ... and for at least this long
    private const int ScanTimeoutMs = 5000;    // per day before moving on

    /// <summary>Scan progress for the agenda widget: days done of 14.</summary>
    public int ScanDone { get; private set; }
    public int ScanTotal { get; private set; }
    public List<int> ScanSkipped { get; } = new();

    public Tracker(Plugin plugin) => this.plugin = plugin;

    public bool IsOnIsland
    {
        get
        {
            var mji = MJIManager.Instance();
            return mji != null && mji->IsPlayerInSanctuary;
        }
    }

    public bool IsScanning => scanTarget >= 0 || scanQueue.Count > 0 || (scanRetry.Count > 0 && !scanRetried) || scanRestoreCycle >= 0;

    /// <summary>Raw agenda values from the last read, shown in Settings → Diagnostics.</summary>
    public string LastAgendaDiagnostics { get; private set; } = "Agenda not opened yet.";

    /// <summary>Finished granaries found on the island's plots (0 if the plots weren't readable).</summary>
    private int PlacedGranaries { get; set; }

    private static int[] Pad(List<int> levels, int length) =>
        levels.Concat(Enumerable.Repeat(0, Math.Max(0, length - levels.Count))).Take(Math.Max(length, levels.Count)).ToArray();

    /// <summary>Raw building values, shown in Settings → Diagnostics.</summary>
    public string LastBuildingDiagnostics { get; private set; } = "Island not visited yet.";
    public string LastStockDiagnostics { get; private set; } = "Stock: not read yet.";
    public string LastDemandDiagnostics { get; private set; } = "Supply & demand: not read yet.";
    public string LastToolDiagnostics { get; private set; } = "Tool bits: not read yet.";

    /// <summary>
    /// Called every frame; cheap checks first, heavy reads throttled by the caller. Returns whether anything was
    /// read that could change the saved state (on the island, or the agenda open), so the caller only saves then.
    /// </summary>
    public bool Update(CharacterState ch, DateTime now)
    {
        var agent = AgentMJICraftSchedule.Instance();
        var agendaOpen = agent != null && agent->AgentInterface.IsAgentActive() && agent->Data != null;
        ReadWorkshopAgenda(ch, now);
        StepScan();

        var mji = MJIManager.Instance();
        if (mji == null || !mji->IsPlayerInSanctuary)
            return agendaOpen;

        ReadPasture(mji, ch.Get(Chore.Pasture), now);
        ReadCropland(mji, ch.Get(Chore.Cropland), now);
        ReadGranaries(mji, ch.Get(Chore.Granary), now);
        ReadIslandStats(mji, ch, now);
        ReadSupply(mji, ch, now);
        return true;
    }

    // ------------------------------------------------------- island stats

    private DateTime lastStockRead = DateTime.MinValue;

    private void ReadStock(IslandSnapshot s, DateTime now)
    {
        var fresh = new Dictionary<uint, int>();
        var source = "currency";
        var currency = CurrencyManager.Instance();
        if (currency != null)
            foreach (var (pouchId, itemId) in plugin.Data.PouchItems)
                fresh[pouchId] = (int)currency->GetItemCount(itemId);

        if (fresh.Values.All(v => v == 0))
        {
            // Nothing from the currency buckets (not loaded yet?): try the storehouse list.
            fresh.Clear();
            source = "storehouse list";
            var pouch = AgentMJIPouch.Instance();
            var data = pouch == null ? null : pouch->InventoryData;
            if (data != null)
                foreach (ref var item in data->Inventory)
                    if (item.ItemId != 0 && plugin.Data.PouchNames.ContainsKey(item.RowId))
                        fresh[item.RowId] = Math.Max(0, item.StackSize);
        }

        var nonZero = fresh.Values.Count(v => v > 0);
        LastStockDiagnostics = $"Stock: {nonZero} materials in stock (from {source}); " +
            $"laver={fresh.GetValueOrDefault(5u)}, palm log={fresh.GetValueOrDefault(10u)}";
        if (nonZero == 0)
            return;
        s.Stock = fresh;
        s.StockSeenUtc = now;
    }


    private void ReadIslandStats(MJIManager* mji, CharacterState ch, DateTime now)
    {
        ref var island = ref mji->IslandState;
        var s = ch.Island;
        s.SeenUtc = now;
        s.Rank = island.CurrentRank;
        s.Xp = island.CurrentXP;
        s.ProgressRow = island.CurrentProgress;
        s.CabinLevel = island.CabinLevel;
        s.Groove = (int)mji->CurrentGroove;
        var demand = $"Supply & demand: loaded={DemandLoaded(mji)} dirty={mji->DemandDirty} · " +
            $"game cycle day {mji->CurrentCycleDay}, expected {IslandTime.CycleNumber(now) - 1} · popularity {mji->CurrentPopularity}/{mji->NextPopularity}";
        if (demand != LastDemandDiagnostics)
            Plugin.Log.Information(demand); // rare: only when the game loads new data or the day changes
        LastDemandDiagnostics = demand;
        if (DemandLoaded(mji) && mji->CurrentCycleDay == IslandTime.CycleNumber(now) - 1)
        {
            s.CurrentPopularity = mji->CurrentPopularity;
            s.NextPopularity = mji->NextPopularity;
            s.PopularityWeek = IslandTime.WeekStart(now);
        }

        var workshops = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            var w = island.Workshops[i];
            workshops.Add(IsBuilt(w.Item1, w.Item5) ? w.Item4 + 1 : 0);
        }

        var granaries = new List<int>();
        for (var i = 0; i < 2; i++)
        {
            var g = island.Granaries[i];
            granaries.Add(IsBuilt(g.Item1, g.Item5) ? g.Item4 + 1 : 0);
        }

        // What's standing on each plot, by building model. On at least one island IslandState reported a
        // 4th workshop and no granaries when there were 3 and 2, so the plots win when they list anything.
        var placed = new List<(int Kind, int Level, bool Building)>();
        foreach (ref var p in mji->BuildingPlacements)
            if (plugin.Data.BuildingBySgb.TryGetValue(p.SgbId, out var b))
                placed.Add(b);
        var placedWorkshops = placed.Where(b => b.Kind == IslandData.KindWorkshop && !b.Building).Select(b => b.Level).ToList();
        var placedGranaries = placed.Where(b => b.Kind == IslandData.KindGranary && !b.Building).Select(b => b.Level).ToList();

        s.WorkshopLevels = placedWorkshops.Count > 0 ? Pad(placedWorkshops, 4) : workshops.ToArray();
        s.GranaryLevels = placedGranaries.Count > 0 ? Pad(placedGranaries, 2) : granaries.ToArray();
        s.BuildingsFromPlots = placed.Count > 0;
        PlacedGranaries = placedGranaries.Count;

        var raw = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var w = island.Workshops[i];
            raw.Add($"W{i + 1}(place {w.Item1}, level {w.Item4}, building {w.Item5})");
        }
        for (var i = 0; i < 2; i++)
        {
            var g = island.Granaries[i];
            raw.Add($"G{i + 1}(place {g.Item1}, level {g.Item4}, building {g.Item5})");
        }
        raw.Add("· plots: " + (placed.Count == 0 ? "none recognised" :
            string.Join(", ", placed.Select(b => $"{(b.Kind == 0 ? "Cabin" : b.Kind == 1 ? "Workshop" : "Granary")} {b.Level}{(b.Building ? " (building)" : "")}"))));
        LastBuildingDiagnostics = string.Join(" ", raw);

        var landmarks = 0;
        var landmarkIds = new List<uint>();
        var constructing = placed.Count(b => b.Building);
        for (var i = 0; i < island.LandmarkIds.Length; i++)
        {
            if (island.LandmarkIds[i] == 0)
                continue;
            landmarkIds.Add(island.LandmarkIds[i]);
            if (island.LandmarkUnderConstruction[i] == 0)
                landmarks++;
            else
                constructing++;
        }
        s.LandmarkIds = landmarkIds;
        s.UnderConstruction = constructing;

        // Free plots and landmark slots: cleared by the village development level, minus what's on them.
        int village = island.VillageDevelopmentLevel;
        s.VillageLevel = village;
        s.BuildingPlotsOpen = plugin.Data.BuildingPlotDevLevels.Count(l => l <= village);
        s.BuildingPlotsUsed = placed.Count > 0
            ? placed.Count(b => b.Kind != IslandData.KindCabin)
            : workshops.Count(l => l > 0) + granaries.Count(l => l > 0); // plot list unreadable: fall back
        s.LandmarkSlotsOpen = plugin.Data.LandmarkSlotDevLevels.Count(l => l <= village);
        s.LandmarkSlotsUsed = landmarkIds.Count;
        LastBuildingDiagnostics += $" · village level {village}: plots {s.BuildingPlotsUsed}/{s.BuildingPlotsOpen} used, " +
            $"landmark slots {s.LandmarkSlotsUsed}/{s.LandmarkSlotsOpen} used, under construction {s.UnderConstruction}";
        s.LandmarkCount = landmarks;

        // Storehouse counts, once a second. Island materials live in the game's currency buckets
        // (CurrencyManager), which update as soon as something is gathered or collected. The
        // storehouse agent's list is only a fallback: it is refreshed only while that window is open.
        if ((now - lastStockRead).TotalSeconds < 1)
            return;
        lastStockRead = now;
        ReadStock(s, now);

        // Owned tools: a 3-byte bitfield where MJIKeyItem row n is bit n - 1. Read directly, because the
        // game library's own check uses bit n, and throws past the end.
        var keyBits = mji->IslandState.UnlockedKeyItems.ToArray();
        bool Owned(uint row) => row > 0 && (row - 1) / 8 < keyBits.Length && (keyBits[(int)((row - 1) / 8)] & (1 << (int)((row - 1) % 8))) != 0;
        LastToolDiagnostics = $"Tool bits: {string.Join(" ", keyBits.Select(b => b.ToString("X2")))} · " +
            string.Join(", ", plugin.Data.Tools.Select(t => $"{t.KeyItemId}={(Owned(t.KeyItemId) ? 1 : 0)}"));
        foreach (var tool in plugin.Data.Tools)
        {
            if (Owned(tool.KeyItemId))
                s.OwnedTools.Add(tool.KeyItemId);
            else
                s.OwnedTools.Remove(tool.KeyItemId);

            if (mji->IsRecipeUnlocked((ushort)tool.RecipeId))
                s.UnlockedRecipes.Add(tool.RecipeId);
        }

        // Feed and restraints: unlocked, and crafted at least once (the product has been in the storehouse).
        foreach (var r in plugin.Data.ProductRecipes)
        {
            if (mji->IsRecipeUnlocked((ushort)r.RecipeId))
                s.UnlockedRecipes.Add(r.RecipeId);
            if (s.StockSeenUtc != default && s.Stock.GetValueOrDefault(r.ProductPouchId) > 0)
                ch.CraftedRecipes.Add(r.RecipeId);
        }
    }

    /// <summary>Whether the game has fetched popularity and supply data, and it isn't out of date.</summary>
    private bool DemandLoaded(MJIManager* mji)
    {
        if (mji->DemandDirty)
            return false;
        var bytes = mji->SupplyAndDemandShifts;
        foreach (var id in plugin.Data.Crafts.Keys)
            if (id < bytes.Length && bytes[(int)id] != 0)
                return true;
        return false; // never fetched
    }

    /// <summary>
    /// The game keeps one byte per craft: high nibble = supply tier (0 Nonexistent … 4 Overflowing),
    /// low nibble = demand shift (0 Skyrocketing … 4 Plummeting). It is filled once the game has
    /// fetched supply data (opening the agenda's supply/demand view does this).
    /// </summary>
    private void ReadSupply(MJIManager* mji, CharacterState ch, DateTime now)
    {
        // Right after a reset the game can still be on yesterday's cycle; don't file that under today.
        var cycle = IslandTime.CycleNumber(now);
        if (!DemandLoaded(mji) || mji->CurrentCycleDay != cycle - 1)
            return;

        var bytes = mji->SupplyAndDemandShifts;
        var season = EnsureSeason(ch, now);
        var hour = (int)(now - IslandTime.DayStart(now)).TotalHours;

        // Keep the earliest reading of each day: it has the fewest of our own sales mixed in. Nothing
        // can finish in the first 4 hours, so until then a newer reading may replace an older one.
        if (hour >= ShortestCraftHours && season.SupplyReadHour[cycle - 1] >= 0 && season.SupplyReadHour[cycle - 1] <= hour)
            return;
        season.SupplyReadHour[cycle - 1] = hour;

        foreach (var id in plugin.Data.Crafts.Keys)
            if (id < bytes.Length)
                season.SupplyFor(id)[cycle - 1] = bytes[(int)id];
    }

    /// <summary>
    /// Workshops and granaries: PlaceId is 0 when nothing is built there. BuildingLevel is stored one
    /// lower than shown in game (Workshop III reads 2), per FFXIVClientStructs' docs.
    /// </summary>
    private static bool IsBuilt(byte placeId, bool underConstruction) => placeId != 0 && !underConstruction;

    /// <summary>
    /// Rest days for both weeks, bit n = cycle n (0-13), or 0 while they aren't known. Each week always has
    /// at least one, so a week without any means they aren't loaded. From the agenda when it has them, else
    /// from the manager's list (four cycle numbers, always in order).
    /// </summary>
    private static uint RestMask(AgentMJICraftSchedule.ScheduleData* data)
    {
        var mask = data->RestCycles & 0x3FFF;
        if ((mask & 0x7F) != 0 && mask >> 7 != 0)
            return mask;

        var mji = MJIManager.Instance();
        if (mji == null)
            return 0;
        var days = mji->CraftworksRestDays;
        return days[0] < days[1] && days[1] < 7 && days[2] >= 7 && days[2] < days[3] && days[3] < 14
            ? (1u << days[0]) | (1u << days[1]) | (1u << days[2]) | (1u << days[3])
            : 0;
    }

    /// <summary>Whether agenda cycle 0-13 is a rest day in game (false if rest days aren't known yet).</summary>
    public static bool IsRestDay(AgentMJICraftSchedule.ScheduleData* data, int cycle) =>
        (RestMask(data) & (1u << cycle)) != 0;

    /// <summary>
    /// Records the rest days of both weeks. They come from the rest-day list, not from paging to the day:
    /// the agenda has nothing to load for a rest day.
    /// </summary>
    private static void RecordRestDays(AgentMJICraftSchedule.ScheduleData* data, CharacterState ch, DateTime now)
    {
        var mask = RestMask(data);
        if (mask == 0)
            return;

        var season = EnsureSeason(ch, now);
        var rests = new HashSet<DateTime>();
        for (var c = 0; c < 14; c++)
        {
            var day = IslandTime.WeekStart(now).AddDays(c);
            if ((mask & (1u << c)) != 0)
            {
                rests.Add(day);
                ch.ScheduledDays.Add(day);
                ch.AgendaByDay[day] = new();
                if (c < 7)
                {
                    season.RestCycles.Add(c + 1);
                    season.Agenda.Remove(c + 1);
                }
                continue;
            }

            // No longer a rest day: forget it until its schedule has been seen.
            if (ch.AgendaByDay.TryGetValue(day, out var shops) && shops.Count == 0)
            {
                ch.AgendaByDay.Remove(day);
                ch.ScheduledDays.Remove(day);
            }
            if (c < 7)
                season.RestCycles.Remove(c + 1);
        }
        ch.GameRestDays = rests;
        UpdateNextWeek(ch, now);
    }

    public static SeasonLog EnsureSeason(CharacterState ch, DateTime now)
    {
        var week = IslandTime.WeekStart(now);
        if (ch.Season.WeekStart != week)
        {
            ch.Season = new SeasonLog { WeekStart = week };
        }
        return ch.Season;
    }

    // ---------------------------------------------------------------- pasture

    /// <summary>Daily resets of feed the pasture should have in stock (today's next reset and the one after).</summary>
    public const int FeedDays = 2;

    private void ReadPasture(MJIManager* mji, ChoreState state, DateTime now)
    {
        if (mji->GetPastureSlotCount() == 0)
        {
            Set(state, now, true, "No pasture built.");
            return;
        }

        var handler = mji->PastureHandler;
        if (handler == null)
            return;

        int animals = 0, leavings = 0, notCared = 0;
        var feedUse = new Dictionary<uint, int>(); // feed item id → animals eating it
        foreach (ref var a in handler->MJIAnimals)
        {
            if (a.BNPCNameId == 0)
                continue;
            animals++;
            if (a.UnderCare && a.AutoFoodItemId != 0)
                feedUse[a.AutoFoodItemId] = feedUse.GetValueOrDefault(a.AutoFoodItemId) + 1;
            if (a.AutoAvailableLeavings1 > 0 || a.AutoAvailableLeavings2 > 0)
                leavings++;
            if (!a.UnderCare || a.CareHalted)
                notCared++;
        }

        if (animals == 0)
        {
            Set(state, now, true, "No animals in the pasture.");
            return;
        }

        // Feed: each animal under care eats one of its feed at every daily reset, and care stops when
        // the storehouse runs out. Want enough for the next two resets.
        var feedLines = new List<string>();
        var feedShort = 0;
        var currency = CurrencyManager.Instance();
        foreach (var (itemId, count) in feedUse)
        {
            var need = count * FeedDays;
            var have = currency == null ? -1 : (int)currency->GetItemCount(itemId);
            var name = plugin.Data.ItemName(itemId);
            if (have >= 0 && have < need)
            {
                feedShort++;
                feedLines.Add($"{name} {have}/{need} (short {need - have})");
            }
            else
            {
                feedLines.Add($"{name} {have}/{need}");
            }
        }

        var problems = new List<string>();
        if (leavings > 0) problems.Add($"{leavings} animal(s) have leavings to collect");
        if (notCared > 0) problems.Add($"{notCared} animal(s) not under care");
        if (feedShort > 0) problems.Add($"not enough feed for {FeedDays} days: {string.Join(", ", feedLines.Where(l => l.Contains("short")))}");
        state.Short = Short((leavings, $"{leavings} to collect"), (notCared, $"{notCared} not cared"), (feedShort, "feed low"));
        var feedText = feedLines.Count == 0 ? "" : $" Feed for {FeedDays} days: {string.Join(", ", feedLines)}.";
        Set(state, now, problems.Count == 0,
            (problems.Count == 0
                ? $"All {animals} animals collected and under care."
                : string.Join("; ", problems) + ".") + feedText);
    }

    // --------------------------------------------------------------- cropland

    private void ReadCropland(MJIManager* mji, ChoreState state, DateTime now)
    {
        if (mji->GetFarmSlotCount() == 0)
        {
            Set(state, now, true, "No cropland built.");
            return;
        }

        var farm = mji->FarmState;
        if (farm == null)
            return;

        int slots = Math.Min((int)mji->GetFarmSlotCount(), farm->FarmSlotFlags.Length);
        if (slots == 0)
            return;

        int planted = 0, empty = 0, uncollected = 0, notCared = 0;
        for (var i = 0; i < slots; i++)
        {
            var flags = farm->FarmSlotFlags[i];
            if (farm->SeedType[i] == 0 && flags == 0)
            {
                empty++;
                continue;
            }

            planted++;
            if (farm->GardenerYield[i] > 0)
                uncollected++;
            if (!flags.HasFlag(FarmSlotFlags.UnderCare) || flags.HasFlag(FarmSlotFlags.CareHalted))
                notCared++;
        }

        // Before the cropland layout loads every slot reads as empty; don't record that.
        if (planted == 0 && !farm->LayoutInitialized)
            return;

        var problems = new List<string>();
        if (uncollected > 0) problems.Add($"{uncollected} plot(s) have produce to collect");
        if (notCared > 0) problems.Add($"{notCared} plot(s) not under care");
        if (empty > 0 && plugin.Config.RequireAllPlotsPlanted) problems.Add($"{empty} plot(s) empty");
        state.Short = Short((uncollected, $"{uncollected} to collect"), (notCared, $"{notCared} not cared"),
                            (plugin.Config.RequireAllPlotsPlanted ? empty : 0, $"{empty} empty"));
        Set(state, now, problems.Count == 0,
            problems.Count == 0
                ? $"All {planted} plots collected and under care."
                : string.Join("; ", problems) + ".");
    }

    // --------------------------------------------------------------- granary

    private void ReadGranaries(MJIManager* mji, ChoreState state, DateTime now)
    {
        var granaries = mji->GranariesState;
        if (granaries == null)
            return;

        var nowUnix = new DateTimeOffset(now).ToUnixTimeSeconds();
        var parts = new List<string>();
        var ok = true;
        var built = 0;
        var toCollect = 0;
        var idle = 0;

        for (var i = 0; i < granaries->Granary.Length; i++)
        {
            var info = mji->IslandState.Granaries[i];
            // (PlaceId, GlamourLevel, HoursToCompletion, BuildingLevel, UnderConstruction)
            ref var gs = ref granaries->Granary[i];
            var active = gs.ActiveExpeditionId != 0 || gs.FinishTime != 0 || gs.RareResourceCount > 0;
            if (!IsBuilt(info.Item1, info.Item5) && i >= PlacedGranaries && !active)
                continue;
            built++;

            ref var g = ref granaries->Granary[i];
            var waiting = g.RareResourceCount;
            foreach (var c in g.NormalResourceCounts)
                waiting += c;

            var running = g.ActiveExpeditionId != 0 && g.FinishTime > nowUnix;
            var status = new List<string>();
            if (waiting > 0) { status.Add($"{waiting} item(s) to collect"); toCollect++; }
            if (!running) { status.Add("no expedition running"); idle++; }
            if (status.Count > 0) ok = false;
            else
            {
                var ends = DateTimeOffset.FromUnixTimeSeconds(g.FinishTime).UtcDateTime;
                status.Add($"running, ends in {IslandTime.Until(now, ends)}");
            }

            parts.Add($"Granary {i + 1}: {string.Join(", ", status)}");
        }

        if (built == 0)
        {
            Set(state, now, true, "No granary built.");
            return;
        }

        state.Short = Short((toCollect, "collect"), (idle, idle == 1 ? "1 idle" : $"{idle} idle"));
        Set(state, now, ok, string.Join(". ", parts) + ".");
    }

    // -------------------------------------------------------------- workshop

    /// <summary>
    /// The workshop agenda is only in memory while the agenda window is open, and only for the
    /// cycle currently displayed. Cycle 0-6 = this week (Tue..Mon), 7-13 = next week.
    /// </summary>
    private void ReadWorkshopAgenda(CharacterState ch, DateTime now)
    {
        var agent = AgentMJICraftSchedule.Instance();
        if (agent == null || !agent->AgentInterface.IsAgentActive() || agent->Data == null)
            return;

        var mji = MJIManager.Instance();
        if (mji == null)
            return;

        var data = agent->Data;
        if ((data->Flags2 & AgentMJICraftSchedule.DataFlags2.ReviewMaterialsOnly) != 0)
            return; // only the material allocation window is open; no schedule is loaded
        RecordRestDays(data, ch, now);
        int cycle = data->CycleDisplayed;
        if (cycle is < 0 or > 13)
            return;

        // Only record once the game has loaded this day's schedule (switching days, especially to next
        // week, fetches from the server). While scanning, only record the day the scan is settled on.
        if (!AgendaReady(data))
            return;
        if (IsScanning && (!scanSettled || cycle != scanTarget))
            return;
        if (IsScanning)
            scanRecorded = cycle;

        var builtWorkshops = ch.Island.WorkshopLevels.Count(l => l > 0);
        if (builtWorkshops == 0)
            builtWorkshops = 4; // island stats not read yet; the agenda only lists real workshops anyway

        // The game doesn't load a schedule for a rest day, so what's in memory may be the last day shown.
        var rest = IsRestDay(data, cycle);
        var scheduled = 0;
        for (var i = 0; !rest && i < builtWorkshops && i < data->WorkshopSchedules.Length; i++)
            if (data->WorkshopSchedules[i].NumScheduleEntries > 0)
                scheduled++;

        // Workshops actually used: the most seen scheduled on any day (a built but unused workshop
        // shouldn't make every day look unfinished).
        var island = ch.Island;
        if (scheduled > island.WorkshopsInUse)
            island.WorkshopsInUse = Math.Min(scheduled, Math.Max(builtWorkshops, scheduled));
        var needed = island.WorkshopsInUse > 0 ? island.WorkshopsInUse : builtWorkshops;

        var restDays = mji->CraftworksRestDays;
        var week = cycle / 7;
        var dayOfWeek = cycle % 7;

        LastAgendaDiagnostics =
            $"cycle shown {cycle} (week {week + 1} day {dayOfWeek + 1}) · scheduled workshops {scheduled}/{builtWorkshops} (in use {needed}) · " +
            $"RestCycles 0x{data->RestCycles:X} NewRestCycles 0x{data->NewRestCycles:X} · CraftworksRestDays [{string.Join(", ", restDays.ToArray())}] · " +
            $"flags {data->Flags1}/{data->Flags2} update {data->UpdateState} · " +
            $"rest={rest}";

        var day = IslandTime.WeekStart(now).AddDays(cycle);
        var dayOk = rest || (scheduled > 0 && scheduled >= needed);

        if (dayOk) ch.ScheduledDays.Add(day);
        else ch.ScheduledDays.Remove(day);

        // Every day's crafts (both weeks), for the materials list.
        var dayShops = new List<List<AgendaCraft>>();
        if (!rest)
        {
            for (var i = 0; i < builtWorkshops && i < data->WorkshopSchedules.Length; i++)
            {
                var list = new List<AgendaCraft>();
                ref var w = ref data->WorkshopSchedules[i];
                for (var e = 0; e < w.NumScheduleEntries && e < w.EntryData.Length; e++)
                {
                    ref var entry = ref w.EntryData[e];
                    list.Add(new AgendaCraft(entry.CraftObjectId, entry.StartingSlot, entry.Duration, entry.Efficient));
                }
                dayShops.Add(list);
            }
        }
        if (rest || scheduled > 0)
            ch.AgendaByDay[day] = dayShops;
        else
            ch.AgendaByDay.Remove(day);

        // Record this week's agendas for the solver (sold crafts change supply, past days fix groove).
        if (cycle < 7)
        {
            var season = EnsureSeason(ch, now);
            var cycleNo = cycle + 1;
            if (rest)
            {
                season.RestCycles.Add(cycleNo);
                season.Agenda.Remove(cycleNo);
            }
            else
            {
                season.RestCycles.Remove(cycleNo);
                var shops = new List<List<AgendaCraft>>();
                for (var i = 0; i < builtWorkshops && i < data->WorkshopSchedules.Length; i++)
                {
                    var list = new List<AgendaCraft>();
                    ref var w = ref data->WorkshopSchedules[i];
                    for (var e = 0; e < w.NumScheduleEntries && e < w.EntryData.Length; e++)
                    {
                        ref var entry = ref w.EntryData[e];
                        list.Add(new AgendaCraft(entry.CraftObjectId, entry.StartingSlot, entry.Duration, entry.Efficient));
                    }
                    shops.Add(list);
                }
                season.Agenda[cycleNo] = shops;
            }
        }

        // Opening the agenda at all counts as today's workshop check.
        var today = IslandTime.DayStart(now);
        var check = ch.Get(Chore.WorkshopCheck);
        if (day == today || check.LastSeenUtc < today)
        {
            var todayText = ch.ScheduledDays.Contains(today) ? "today's cycle is scheduled" : "today's cycle not seen scheduled";
            Set(check, now, true, $"Agenda checked; {todayText}.");
        }

        UpdateNextWeek(ch, now);

        // Prune old days so the config doesn't grow forever.
        ch.ScheduledDays.RemoveWhere(d => d < IslandTime.WeekStart(now));
        foreach (var old in ch.AgendaByDay.Keys.Where(d => d < IslandTime.WeekStart(now)).ToList())
            ch.AgendaByDay.Remove(old);
    }

    private static bool HasCrafts(CharacterState ch, DateTime day) =>
        ch.AgendaByDay.TryGetValue(day, out var shops) && shops.Any(w => w.Count > 0);

    public static void UpdateNextWeek(CharacterState ch, DateTime now)
    {
        var next = IslandTime.NextWeekStart(now);
        var days = Enumerable.Range(0, 7).Select(i => next.AddDays(i)).ToList();
        // A day counts when the agenda showed it scheduled or resting, or when the imported plan for
        // next week makes it a rest day (the game always has two rest days a week; nothing to set).
        var planRest = ch.ImportedPlans.TryGetValue(next, out var plan)
            ? plan.Days.Where(d => d.Rest && d.Cycle is >= 1 and <= 7).Select(d => next.AddDays(d.Cycle - 1)).ToHashSet()
            : new HashSet<DateTime>();
        var set = days.Count(d => ch.ScheduledDays.Contains(d) || (planRest.Contains(d) && !HasCrafts(ch, d)));
        var state = ch.Get(Chore.WorkshopNextWeek);
        state.LastSeenUtc = now;
        state.Ok = set == 7;
        state.Short = $"{set}/7 set";
        state.Detail = set == 7
            ? "All 7 cycles of next week are scheduled or rest days."
            : $"{set}/7 cycles of next week confirmed. Open the agenda and page through next week (or use Scan).";
    }

    /// <summary>Pages the open agenda window through all 14 cycles (this week and next) so they can be read.</summary>
    public bool StartScan()
    {
        var agent = AgentMJICraftSchedule.Instance();
        if (agent == null || !agent->AgentInterface.IsAgentActive() || agent->Data == null || plugin.AgendaWriter.Busy)
            return false;

        scanQueue.Clear();
        scanRetry.Clear();
        ScanSkipped.Clear();
        for (var c = 0; c <= 13; c++)
            scanQueue.Enqueue(c);
        ScanTotal = 14;
        ScanDone = 0;
        scanRetried = false;
        scanRestoreCycle = agent->Data->CycleDisplayed;
        scanTarget = -1;
        return true;
    }

    /// <summary>Drops a running scan (logout or character switch).</summary>
    public void StopScan()
    {
        scanQueue.Clear();
        scanRetry.Clear();
        scanTarget = -1;
        scanRestoreCycle = -1;
    }

    private static bool readyFlagSeen;

    /// <summary>
    /// Whether the agenda has finished loading the displayed day (rest days: as soon as it isn't busy). Uses the agent's "schedule data
    /// available" flag once it has been seen set at least once (so a wrong guess about the flag can't
    /// block reading forever), and waits while the agent reports it's busy.
    /// </summary>
    public static bool AgendaReady(AgentMJICraftSchedule.ScheduleData* data)
    {
        // Rest days have no schedule to load, so the agenda's flags never say they're ready.
        if (data->CycleDisplayed <= 13 && IsRestDay(data, data->CycleDisplayed))
            return true;

        var available = (data->Flags2 & AgentMJICraftSchedule.DataFlags2.ScheduleDataAvailable) != 0;
        if (available)
            readyFlagSeen = true;
        var busy = (data->Flags2 & (AgentMJICraftSchedule.DataFlags2.DisableInteraction |
                                    AgentMJICraftSchedule.DataFlags2.DerivedDataDirty)) != 0;
        return (available || !readyFlagSeen) && !busy;
    }

    /// <summary>Whether any workshop has crafts on the displayed day.</summary>
    public static bool AnyScheduled(AgentMJICraftSchedule.ScheduleData* data)
    {
        for (var i = 0; i < data->WorkshopSchedules.Length; i++)
            if (data->WorkshopSchedules[i].NumScheduleEntries > 0)
                return true;
        return false;
    }

    private void StepScan()
    {
        if (!IsScanning)
            return;

        var agent = AgentMJICraftSchedule.Instance();
        if (agent == null || !agent->AgentInterface.IsAgentActive() || agent->Data == null)
        {
            // Agenda closed mid-scan: stop.
            StopScan();
            return;
        }

        // Rest days are recorded from the rest-day list, so there's no need to page to them.
        if (scanTarget >= 0 && IsRestDay(agent->Data, scanTarget))
        {
            ScanDone++;
            scanTarget = -1;
            return;
        }

        if (scanTarget >= 0)
        {
            // Wait until the day is shown and loaded for a few frames in a row; ReadWorkshopAgenda then
            // records it (scanRecorded) and the scan moves on. Days that never load get one retry.
            var nowMs = Environment.TickCount64;
            var ready = agent->Data->CycleDisplayed == scanTarget && AgendaReady(agent->Data);
            if (!ready) scanReadyFrames = 0;
            else if (scanReadyFrames++ == 0) scanReadySince = nowMs;
            scanSettled = scanReadyFrames >= ScanSettleFrames && nowMs - scanReadySince >= ScanSettleMs;

            if (scanRecorded == scanTarget)
            {
                ScanDone++;
                scanTarget = -1;
            }
            else if (nowMs - scanStart > ScanTimeoutMs)
            {
                Plugin.Log.Information($"Agenda scan: cycle {scanTarget} didn't load (shown {agent->Data->CycleDisplayed}, rest mask 0x{RestMask(agent->Data):X}, " +
                    $"flags {agent->Data->Flags1}/{agent->Data->Flags2}, update {agent->Data->UpdateState})");
                if (scanRetried) { ScanSkipped.Add(scanTarget); ScanDone++; }
                else scanRetry.Add(scanTarget);
                scanTarget = -1;
            }
            return;
        }

        if (scanQueue.Count == 0 && scanRetry.Count > 0 && !scanRetried)
        {
            scanRetried = true;
            foreach (var c in scanRetry)
                scanQueue.Enqueue(c);
            scanRetry.Clear();
        }

        if (scanQueue.Count > 0)
        {
            scanTarget = scanQueue.Dequeue();
            if (IsRestDay(agent->Data, scanTarget))
                return; // counted on the next step
            scanStart = Environment.TickCount64;
            scanReadyFrames = 0;
            scanSettled = false;
            scanRecorded = -1;
            agent->SetDisplayedCycle(scanTarget);
        }
        else if (scanRestoreCycle >= 0)
        {
            agent->SetDisplayedCycle(scanRestoreCycle);
            scanRestoreCycle = -1;
        }
    }

    private static string Short(params (int Count, string Text)[] parts) =>
        string.Join(" · ", parts.Where(p => p.Count > 0).Select(p => p.Text));

    private static void Set(ChoreState state, DateTime now, bool ok, string detail)
    {
        state.LastSeenUtc = now;
        state.Ok = ok;
        state.Detail = detail;
    }
}
