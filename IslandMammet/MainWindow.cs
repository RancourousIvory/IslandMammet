using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using RancourousIvory.Theme;

namespace IslandMammet;

public sealed class MainWindow : ThemedWindow
{
    private static readonly Vector4 Green = MammetTheme.Good;
    private static readonly Vector4 Amber = MammetTheme.Warn;
    private static readonly Vector4 Red = MammetTheme.Bad;
    private static readonly Vector4 Grey = MammetTheme.Muted;

    private readonly Plugin plugin;
    private bool openSettingsTab;
    private bool showNextWeek;
    private string? scanMessage;
    private string excludeFilter = string.Empty;

    public MainWindow(Plugin plugin) : base("Island Mammet###IslandMammetMain")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(460, 260), MaximumSize = new Vector2(1000, 1200) };
    }

    public void OpenSettings()
    {
        IsOpen = true;
        openSettingsTab = true;
    }

    public override void Draw()
    {
        var ch = plugin.Character;
        if (ch == null)
        {
            ImGui.TextUnformatted("Log in to a character to see island chores.");
            return;
        }

        var now = DateTime.UtcNow;
        ImGui.TextUnformatted($"Island cycle {IslandTime.CycleNumber(now)}/7 · day resets in {IslandTime.Until(now, IslandTime.NextDayStart(now))}" +
                              $" · week resets in {IslandTime.Until(now, IslandTime.NextWeekStart(now))}");
        if (!plugin.Tracker.IsOnIsland)
            ImGui.TextColored(Grey, "Not on the island — showing the last values seen.");

        if (!ImGui.BeginTabBar("##tabs"))
            return;

        if (ImGui.BeginTabItem("Chores"))
        {
            DrawChores(ch, now);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Workshop plan"))
        {
            DrawPlan(ch, now);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Rank up"))
        {
            DrawRankUp(ch);
            ImGui.EndTabItem();
        }
        var flags = openSettingsTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        openSettingsTab = false;
        if (ImGui.BeginTabItem("Settings", flags))
        {
            DrawSettings();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    // ---------------------------------------------------------------- chores

    private void DrawChores(CharacterState ch, DateTime now)
    {
        foreach (var chore in Plugin.AllChores)
            if (plugin.Config.IsTracked(chore))
                DrawChore(ch, chore, now);

        ImGui.Separator();
        if (ImGui.Button("Scan agenda (this week + next)"))
            scanMessage = plugin.Tracker.StartScan() ? null
                : plugin.AgendaWriter.Busy ? "Wait until the agenda has been set."
                : "Open the workshop agenda (on the island) first.";
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Open the workshop agenda on the island first, then click. Pages the agenda through all 14 cycles so the plugin can record what's scheduled.");

        if (plugin.Tracker.IsScanning)
            ImGui.TextColored(Amber, "Scanning agenda…");
        else if (scanMessage != null)
            ImGui.TextColored(Amber, scanMessage);
    }

    private void DrawChore(CharacterState ch, Chore chore, DateTime now)
    {
        var due = plugin.IsDue(chore, now);
        var done = plugin.IsDone(ch, chore, now);
        var state = ch.Get(chore);

        ImGui.PushID((int)chore);
        var manual = chore == Chore.WorkshopNextWeek
            ? state.ManualDoneUtc >= IslandTime.WeekStart(now)
            : state.ManualDoneUtc >= IslandTime.DayStart(now);
        if (ImGui.Checkbox("##manual", ref manual))
            plugin.MarkDone(chore, manual);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Tick to mark this done by hand for today (or this week, for next-week scheduling).");
        ImGui.SameLine();

        var colour = done ? Green : due ? Amber : Grey;
        var mark = done ? "✓" : due ? "!" : "–";
        ImGui.TextColored(colour, $"{mark} {Plugin.Label(chore)}");
        if (!due)
        {
            ImGui.SameLine();
            ImGui.TextColored(Grey, $"(reminders start cycle {plugin.Config.NextWeekReminderFromCycle})");
        }

        ImGui.Indent(32);
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Grey, plugin.Explain(ch, chore, now));
        if (state.LastSeenUtc != default && chore != Chore.WorkshopNextWeek)
            ImGui.TextColored(Grey, $"Last read {state.LastSeenUtc.ToLocalTime():ddd HH:mm}");
        ImGui.PopTextWrapPos();
        ImGui.Unindent(32);
        ImGui.PopID();
    }

    // ------------------------------------------------------------------ plan

    private void DrawPlan(CharacterState ch, DateTime now)
    {
        var planner = plugin.Planner;
        if (ch.Island.SeenUtc == default)
        {
            ImGui.TextWrapped("Visit your island once so Island Mammet can read your rank, workshops and storehouse.");
            return;
        }

        var season = ch.Season;
        var today = IslandTime.CycleNumber(now);
        if (season.WeekStart != IslandTime.WeekStart(now) || season.SupplyReadHour[today - 1] < 0)
            ImGui.TextColored(Amber, "No supply reading yet today: open the agenda's supply & demand view on the island.");

        if (ImGui.RadioButton("This week", !showNextWeek)) showNextWeek = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("Next week", showNextWeek)) showNextWeek = true;
        ImGui.SameLine();
        if (ImGui.SmallButton("Re-plan"))
            plugin.RequestReplan();
        if (planner.Busy)
        {
            ImGui.SameLine();
            ImGui.TextColored(Grey, "calculating…");
        }

        if (planner.Error != null)
            ImGui.TextColored(Red, $"Solver error: {planner.Error}");

        DrawImport(ch, now);

        // Plan source: imported Squawkbot post or the built-in solver.
        var imported = showNextWeek ? planner.ImportedNextWeek : planner.ImportedThisWeek;
        if (imported != null)
        {
            var prefer = plugin.Config.PreferImportedPlan;
            if (ImGui.RadioButton("Squawkbot plan", prefer)) { plugin.Config.PreferImportedPlan = true; plugin.Config.Save(); }
            ImGui.SameLine();
            if (ImGui.RadioButton("Island Mammet plan", !prefer)) { plugin.Config.PreferImportedPlan = false; plugin.Config.Save(); }
            var solverPlan = showNextWeek ? planner.SolverNextWeek : planner.SolverThisWeek;
            if (solverPlan != null)
            {
                ImGui.SameLine();
                ImGui.TextColored(Grey, $"(Island Mammet's own estimate: {solverPlan.Total:N0})");
            }
        }

        var plan = showNextWeek ? planner.NextWeek : planner.ThisWeek;
        if (plan == null)
        {
            var popularity = ch.Island.PopularityAt(now);
            ImGui.TextWrapped(planner.Busy ? "Planning…"
                : (showNextWeek ? popularity.Next : popularity.This) < 0 && (showNextWeek || today < 7)
                    ? "Popularity for this week isn't known yet: open the agenda's supply & demand view on the island."
                : showNextWeek ? "No plan yet."
                : "Nothing left to plan this week (today's agenda is already running). See next week.");
            return;
        }

        ImGui.PushTextWrapPos(0);
        if (plan.ForNextWeek && !plan.Imported)
            ImGui.TextColored(Grey, "Next week's plan uses next week's popularity only. Supply peaks show up from cycle 1 on, so it firms up day by day.");
        ImGui.TextColored(plan.Imported ? Green : Vector4.One, $"Plan: {plan.Source}");
        ImGui.TextUnformatted($"Estimated total: {plan.Total:N0} cowries · {(plan.Imported ? "imported" : "plan made")} {plan.CreatedUtc.ToLocalTime():ddd HH:mm}");
        foreach (var note in plan.Notes)
            ImGui.TextColored(Amber, note);
        ImGui.PopTextWrapPos();
        DrawAgendaWriteControls(ch, plan);
        ImGui.Separator();

        var data = plugin.Data;
        foreach (var day in plan.Days)
        {
            ImGui.PushID(day.Cycle);
            if (day.Rest)
            {
                ImGui.TextColored(Grey, $"Cycle {day.Cycle}: rest");
                ImGui.PopID();
                continue;
            }

            var certainty = plan.Imported ? "Squawkbot's estimate"
                : day.Certainty >= 0.95 ? "known supply" : $"{day.Certainty:P0} of value from known supply";
            ImGui.TextColored(Green, $"Cycle {day.Cycle}");
            ImGui.SameLine();
            ImGui.TextColored(Grey, $"~{day.Value:N0} cowries · {certainty}");

            if (plugin.Config.AllowAgendaWrites && AgendaWriter.AgendaOpen && !plugin.AgendaWriter.Busy && !plugin.Tracker.IsScanning)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Set in agenda"))
                    plugin.AgendaWriter.Start(plan, [day], ch);
            }

            if (!plan.ForNextWeek)
            {
                var match = plugin.AgendaMatches(ch, day);
                if (match != null)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(match.Value ? Green : Red, match.Value ? "✓ agenda matches" : "✗ agenda differs");
                }
            }

            var n = ch.Island.ActiveWorkshopTiers.Length;
            var mainLabel = day.Fourth == null ? "All workshops" : $"Workshops 1–{day.MainCount}";
            ImGui.Indent(16);
            ImGui.TextWrapped($"{mainLabel}: {Sequence(day.Main)}");
            if (day.Fourth != null)
                ImGui.TextWrapped($"Workshop {n}: {Sequence(day.Fourth)}");
            ImGui.Unindent(16);
            ImGui.PopID();
        }

        ImGui.Separator();
        var planRows = plugin.MaterialRows(ch, plan.Materials);
        var planShort = planRows.Count(r => !r.Done);
        if (ImGui.CollapsingHeader($"Materials for this plan ({planShort} of {planRows.Count} short)###planmats"))
        {
            var c = plugin.Config;
            var changed = false;
            changed |= Check("Widget", c.ShowPlanMaterialsWidget, v => c.ShowPlanMaterialsWidget = v);
            ImGui.SameLine();
            changed |= Check("Widget counts this week", c.PlanMaterialsThisWeek, v => c.PlanMaterialsThisWeek = v);
            ImGui.SameLine();
            changed |= Check("…and next week", c.PlanMaterialsNextWeek, v => c.PlanMaterialsNextWeek = v);
            if (changed)
                c.Save();
            if (ch.Island.StockSeenUtc == default)
                ImGui.TextColored(Grey, "Storehouse not read yet: visit the island.");
            DrawMaterialTable("planmats", planRows, false);
        }

        if (ImGui.CollapsingHeader($"Excluded crafts ({plugin.Config.ExcludedCrafts.Count})"))
            DrawExclusions();

        ImGui.Separator();
        var weekXp = RankUp.XpPerWorkshopHour * ch.Season.Agenda.Values.Sum(s => s.Sum(w => w.Sum(a => a.Hours)));
        ImGui.TextColored(Grey, $"Workshop XP scheduled this week (agendas seen): {weekXp:N0}. Any full 24-hour day earns the same XP; the plan only changes cowries.");

        string Sequence(System.Collections.Generic.List<uint> seq) =>
            string.Join(" → ", seq.Select(id => $"{data.Crafts[id].Name} ({data.Crafts[id].Hours}h)"));
    }

    private string importText = string.Empty;
    private List<string> importProblems = new();
    private string? importMessage;

    /// <summary>Paste a Squawkbot post (weekly recommendations, /alts or /this_week reply) to use as the plan.</summary>
    private void DrawImport(CharacterState ch, DateTime now)
    {
        if (!ImGui.CollapsingHeader("Import a Squawkbot post"))
            return;

        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Grey, "Copy the whole post in Discord (from \"Season …\" down to the totals), then paste it here. It's matched to its week by the dates in the first line.");
        ImGui.PopTextWrapPos();

        if (ImGui.Button("Paste from clipboard and import"))
            Import(ch, ImGui.GetClipboardText() ?? string.Empty, now);
        ImGui.SameLine();
        if (ImGui.Button("Import the text below"))
            Import(ch, importText, now);

        ImGui.InputTextMultiline("##squawk", ref importText, 32 * 1024, new Vector2(-1, 90 * ImGuiHelpers.GlobalScale));

        if (importMessage != null)
            ImGui.TextColored(Green, importMessage);
        foreach (var p in importProblems)
            ImGui.TextColored(Amber, p);

        foreach (var (start, week) in ch.ImportedPlans.OrderBy(p => p.Key))
        {
            var which = start == IslandTime.WeekStart(now) ? "this week" : start == IslandTime.NextWeekStart(now) ? "next week" : start.ToString("MMM d");
            ImGui.TextColored(Grey, $"Season {week.Season} ({which}) imported {week.ImportedUtc.ToLocalTime():ddd HH:mm}");
            ImGui.SameLine();
            if (ImGui.SmallButton($"Remove##rm{start.Ticks}"))
            {
                ch.ImportedPlans.Remove(start);
                plugin.Config.Save();
                plugin.RequestReplan();
            }
        }
    }

    private void Import(CharacterState ch, string text, DateTime now)
    {
        importMessage = null;
        var result = SquawkbotImport.Parse(text, plugin.Data, now);
        importProblems = result.Problems;
        if (result.Week is not { } week)
            return;

        if (week.WeekStart < IslandTime.WeekStart(now))
        {
            importProblems.Insert(0, $"Season {week.Season} is already over.");
            return;
        }

        ch.ImportedPlans[week.WeekStart] = week;
        plugin.Config.PreferImportedPlan = true;
        plugin.Config.Save();
        plugin.RequestReplan();
        showNextWeek = week.WeekStart == IslandTime.NextWeekStart(now);
        importMessage = $"Imported season {week.Season}: {week.Days.Count(d => !d.Rest)} working days, {week.Days.Count(d => d.Rest)} rest.";
        importText = string.Empty;
    }

    private void DrawAgendaWriteControls(CharacterState ch, WeekPlan plan)
    {
        var writer = plugin.AgendaWriter;
        if (!plugin.Config.AllowAgendaWrites)
        {
            ImGui.TextColored(Grey, "Turn on \"Let Island Mammet fill the agenda\" in Settings to set plans in game with one click.");
            return;
        }

        if (writer.Busy)
        {
            ImGui.TextColored(Amber, "Setting the agenda…");
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop"))
                writer.Cancel();
        }
        else if (plugin.Tracker.IsScanning)
        {
            ImGui.TextColored(Grey, "Scanning the agenda…");
        }
        else if (!AgendaWriter.AgendaOpen)
        {
            ImGui.TextColored(Grey, "Open the workshop agenda on the island to set this plan in game.");
        }
        else
        {
            if (ImGui.Button(plan.ForNextWeek ? "Set next week in agenda" : "Set remaining days in agenda"))
                writer.Start(plan, plan.Days, ch);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Fills every empty planned day. Days that already have crafts, or are rest days in game, are skipped.");
            if (plan.ForNextWeek)
                ImGui.TextColored(Amber, "Next week's supply is still unknown, so these days are estimates. Setting one day at a time, as each becomes clearer, earns more.");
        }

        foreach (var line in writer.Log)
            ImGui.TextColored(line.EndsWith(": set.") ? Green : Amber, line);
    }

    private void DrawExclusions()
    {
        var data = plugin.Data;
        var config = plugin.Config;
        foreach (var id in config.ExcludedCrafts.ToList())
        {
            if (!data.Crafts.TryGetValue(id, out var craft)) continue;
            if (ImGui.SmallButton($"× {craft.Name}##ex{id}"))
            {
                config.ExcludedCrafts.Remove(id);
                config.Save();
            }
            ImGui.SameLine();
        }
        ImGui.NewLine();

        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("##exfilter", "Exclude a craft…", ref excludeFilter, 64);
        if (excludeFilter.Length >= 2)
        {
            foreach (var craft in data.Crafts.Values
                         .Where(c => c.Name.Contains(excludeFilter, StringComparison.OrdinalIgnoreCase) && !config.ExcludedCrafts.Contains(c.Id))
                         .Take(8))
            {
                if (ImGui.Selectable($"{craft.Name} ({craft.Hours}h)##sel{craft.Id}"))
                {
                    config.ExcludedCrafts.Add(craft.Id);
                    config.Save();
                    excludeFilter = string.Empty;
                }
            }
        }
    }

    // --------------------------------------------------------------- rank up

    private void DrawRankUp(CharacterState ch)
    {
        if (ch.Island.SeenUtc == default)
        {
            ImGui.TextWrapped("Visit your island once so Island Mammet can read your rank and storehouse.");
            return;
        }

        var status = plugin.RankStatus(ch);
        ImGui.PushTextWrapPos(0);
        if (status.QuestWaiting is { } quest)
        {
            ImGui.TextColored(Amber, $"Island quest waiting: {quest}");
            ImGui.TextColored(Grey, $"Quests give large XP chunks (a finished vision is about {RankUp.VisionXp:N0} XP) and clear new land.");
            ImGui.Spacing();
        }
        if (status.MaxRank)
        {
            ImGui.TextColored(Green, $"Island rank {status.Rank} — max rank.");
        }
        else
        {
            ImGui.TextUnformatted($"Island rank {status.Rank} → {status.Rank + 1}");
            var frac = status.XpNeeded == 0 ? 1f : Math.Clamp(status.Xp / (float)status.XpNeeded, 0f, 1f);
            ImGui.ProgressBar(frac, new Vector2(-1, 0), $"{status.Xp:N0} / {status.XpNeeded:N0} XP");
            var now = DateTime.UtcNow;
            if (RankUp.EstimateFromQueue(plugin.Data, ch, status, plugin.Planner.ThisWeek, plugin.Planner.NextWeek, now) is { } est)
            {
                var span = est.WhenUtc - now;
                var inText = span.TotalHours < 1 ? "under an hour" : span.TotalDays < 1 ? $"{span.TotalHours:0} h" : $"{span.TotalDays:0.0} days";
                ImGui.TextColored(Green, $"Estimated rank up: {est.WhenUtc.ToLocalTime():ddd d MMM, HH:mm} (in {inText})");
                var basis = new List<string>();
                if (est.AgendaDays > 0) basis.Add($"{est.AgendaDays} day(s) set in the agenda");
                if (est.PlanDays > 0) basis.Add($"{est.PlanDays} day(s) from the plan");
                if (est.Extrapolated) basis.Add($"then {status.XpPerDay:N0} XP/day (full schedule) after next week");
                ImGui.TextColored(Grey, basis.Count == 0
                    ? "Workshop XP only (70 per craft hour, when each craft finishes)."
                    : $"Workshop XP only (70 per craft hour, when each craft finishes): {string.Join(", ", basis)}.");
                if (est.AgendaDays == 0)
                    ImGui.TextColored(Grey, "Open the agenda or scan both weeks to use what's actually queued.");

                // Gathering: about 10 XP a node by hand (the summit loop is ~100 XP a lap).
                if (est.XpLeft > 0)
                {
                    var reset = IslandTime.NextDayStart(now).ToLocalTime();
                    ImGui.TextColored(Grey, est.NodesBeforeReset == 0
                        ? $"Gathering: not needed; the workshops cover the rest before the reset ({reset:HH:mm})."
                        : $"Gathering: ≈{est.NodesBeforeReset:N0} nodes (≈{est.NodesBeforeReset / 10.0:N0} summit laps) ranks you up before the reset at {reset:HH:mm}, with the workshops' {est.XpBeforeReset:N0} XP; ≈{est.NodesNow:N0} nodes on their own.");
                }

                if (status.ReadyXp > 0)
                {
                    var done = now.AddHours(12);
                    var extra = status.ReadyNow.Where(i => i.Xp is > 0).Select(i => (done, i.Xp!.Value));
                    if (RankUp.EstimateFromQueue(plugin.Data, ch, status, plugin.Planner.ThisWeek, plugin.Planner.NextWeek, now, extra) is { } boosted)
                        ImGui.TextColored(Green, $"Build what's ready now (≈{status.ReadyXp:N0} XP): rank up by {boosted.WhenUtc.ToLocalTime():ddd d MMM, HH:mm} instead.");
                }
            }
            else if (status.DaysToRank is { } days)
            {
                ImGui.TextColored(Grey, $"About {Math.Ceiling(days):N0} day(s) at a full workshop schedule ({status.XpPerDay:N0} XP/day averaged over the week).");
            }
        }

        if (!string.IsNullOrEmpty(status.Objective))
        {
            ImGui.Spacing();
            ImGui.TextColored(Amber, $"Current objective — {status.Vision}");
            ImGui.TextUnformatted(status.Objective);
        }
        ImGui.PopTextWrapPos();

        ImGui.Separator();
        DrawNeeded(ch);

        ImGui.Separator();
        ImGui.TextColored(Amber, "Rank-up items");
        if (status.Items.Count == 0)
            ImGui.TextColored(Grey, "No building upgrades or tools waiting right now.");

        if (status.FreePlots > 0 || status.FreeLandmarkSlots > 0)
            ImGui.TextColored(Amber, $"Empty: {status.FreePlots} building plot(s), {status.FreeLandmarkSlots} landmark slot(s). They're listed below.");

        // Ready now first, then by XP (biggest first), then unlock rank.
        foreach (var item in status.Items.OrderByDescending(i => i.ReadyNow).ThenByDescending(i => i.AvailableNow)
                     .ThenByDescending(i => i.Xp ?? 0).ThenBy(i => i.RankReq).ThenBy(i => i.Title))
        {
            var colour = item.Ready && item.AvailableNow ? Green : item.AvailableNow ? Amber : Grey;
            var when = item.AvailableNow ? "" : $" (unlocks at rank {item.RankReq})";
            var xp = item.Xp is { } x ? $"  ≈{x:N0} XP" : "";
            ImGui.TextColored(colour, $"{(item.ReadyNow ? "✓" : "●")} {item.Title}{when}{xp}");
            if (item.ReadyNow)
            {
                ImGui.SameLine();
                ImGui.TextColored(Green, "· ready to build");
            }
            ImGui.Indent(20);
            if (item.Note != null)
                ImGui.TextColored(Grey, item.Note);
            if (item.RecipeId is { } toolRecipe)
            {
                var made = false;
                if (ImGui.Checkbox($"Already made##tool{toolRecipe}", ref made) && made)
                {
                    ch.CraftedRecipes.Add(toolRecipe);
                    plugin.Config.Save();
                }
            }
            foreach (var m in item.Materials)
                ImGui.TextColored(m.Short == 0 ? Grey : Red, $"{m.Name}: {m.Have} / {m.Need}{(m.Short > 0 ? $"  (need {m.Short} more)" : "")}");
            ImGui.Unindent(20);
        }

        DrawFirstCrafts(ch, status);

        ImGui.Separator();
        var stockAge = ch.Island.StockSeenUtc == default ? "never" : ch.Island.StockSeenUtc.ToLocalTime().ToString("ddd HH:mm");
        ImGui.TextColored(Grey, $"Storehouse counts read {stockAge}. Building unlock ranks come from the game data. XP figures marked ≈ are from levelling guides (the game data doesn't hold them); see docs/rank-up-research.md.");
    }

    /// <summary>ReSanctuary-style todo list, with targets totalled from the rank-up items.</summary>
    /// <summary>Unlocked feed and restraint recipes never crafted: each first craft gives a one-time XP bonus.</summary>
    private void DrawFirstCrafts(CharacterState ch, RankUpStatus status)
    {
        if (status.FirstCrafts.Count == 0)
            return;
        ImGui.Separator();
        ImGui.TextColored(Amber, $"First crafts ({status.FirstCrafts.Count})");
        ImGui.TextColored(Grey, "The first craft of each recipe gives a one-time XP bonus. A recipe counts as done once its product is seen in the storehouse, or tick it.");
        foreach (var (recipe, name, mats) in status.FirstCrafts)
        {
            ImGui.PushID((int)recipe.RecipeId);
            var done = false;
            if (ImGui.Checkbox("##crafted", ref done) && done)
            {
                ch.CraftedRecipes.Add(recipe.RecipeId);
                plugin.Config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Already crafted");
            ImGui.SameLine();
            var ready = mats.All(m => m.Short == 0);
            ImGui.TextColored(ready ? Green : Amber, $"{name}{(ready ? "  · ready to craft" : "")}");
            ImGui.SameLine();
            ImGui.TextColored(Grey, string.Join(", ", mats.Select(m => $"{m.Name} {m.Have}/{m.Need}")));
            ImGui.PopID();
        }
    }

    private void DrawNeeded(CharacterState ch)
    {
        var c = plugin.Config;
        var rows = plugin.NeededRows(ch);
        var left = rows.Count(r => !r.Done);

        ImGui.TextColored(Amber, $"Needed ({left} of {rows.Count} materials still short)");
        var changed = false;
        changed |= Check("Include next rank's upgrades", c.NeededIncludeNextRank, v => c.NeededIncludeNextRank = v);
        ImGui.SameLine();
        changed |= Check("Hide finished", c.NeededHideDone, v => c.NeededHideDone = v);
        ImGui.SameLine();
        changed |= Check("Widget", c.ShowNeededWidget, v => c.ShowNeededWidget = v);
        if (changed)
            c.Save();

        if (rows.Count == 0)
        {
            ImGui.TextColored(Grey, "Nothing needed right now.");
            return;
        }

        if (rows.FirstOrDefault(r => r.NextBuild != null && !r.Done) is { } first)
            ImGui.TextColored(Amber, $"★ Next build: {first.NextBuild}. Its missing materials are listed first.");

        DrawMaterialTable("needed", rows, c.NeededHideDone);
    }

    /// <summary>Have / need / left / where table shared by the Needed and workshop-materials lists.</summary>
    private void DrawMaterialTable(string id, List<NeededRow> rows, bool hideDone)
    {
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable($"##{id}", 4, flags))
            return;
        ImGui.TableSetupColumn("Material", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Have / need", ImGuiTableColumnFlags.WidthStretch, 2.5f);
        ImGui.TableSetupColumn("Left", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupColumn("Where", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableHeadersRow();

        foreach (var row in rows)
        {
            if (row.Done && hideDone)
                continue;
            ImGui.PushID((int)row.PouchId);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            var granary = row.Source.Kind == SourceKind.Granary;
            var star = row.NextBuild != null && !row.Done ? "★ " : "";
            ImGui.TextColored(row.Done ? Green : granary ? MaterialsWidget.GranaryColour : Vector4.One, $"{(row.Done ? "✓ " : star)}{row.Name}");
            if (star.Length > 0 && ImGui.IsItemHovered())
                ImGui.SetTooltip($"Needed for the next build: {row.NextBuild}");
            if (granary && ImGui.IsItemHovered())
                ImGui.SetTooltip("Can't be gathered or farmed: set a granary expedition for it.");

            ImGui.TableNextColumn();
            var frac = row.Need == 0 ? 1f : Math.Clamp(row.Have / (float)row.Need, 0f, 1f);
            ImGui.ProgressBar(frac, new Vector2(-1, 0), $"{row.Have} / {row.Need}");

            ImGui.TableNextColumn();
            ImGui.TextColored(row.Done ? Grey : Red, row.Done ? "–" : row.Left.ToString());

            ImGui.TableNextColumn();
            if (row.Source.HasLocation)
            {
                if (ImGui.SmallButton(row.Source.ToString()))
                    plugin.FlagOnMap(row.Source);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Flag this gathering spot on the island map.");
            }
            else
            {
                ImGui.TextColored(row.Source.Kind == SourceKind.Granary ? MaterialsWidget.GranaryColour : Grey, row.Source.ToString());
            }
            ImGui.PopID();
        }
        ImGui.EndTable();

        if (rows.Any(r => r.Source.Kind == SourceKind.Granary && !(r.Done && hideDone)))
            ImGui.TextColored(MaterialsWidget.GranaryColour, "Blue: granary expedition only (can't be gathered or farmed).");
    }

    // -------------------------------------------------------------- settings

    private void DrawSettings()
    {
        var c = plugin.Config;
        var changed = false;

        ImGui.TextUnformatted("Track");
        changed |= Check("Pasture: leavings collected, animals under care", c.TrackPasture, v => c.TrackPasture = v);
        changed |= Check("Cropland: produce collected, plots under care", c.TrackCropland, v => c.TrackCropland = v);
        changed |= Check("    Count empty plots as not done", c.RequireAllPlotsPlanted, v => c.RequireAllPlotsPlanted = v);
        changed |= Check("Granary: expeditions collected and running", c.TrackGranary, v => c.TrackGranary = v);
        changed |= Check("Workshop: look at the agenda daily", c.TrackWorkshopCheck, v => c.TrackWorkshopCheck = v);
        changed |= Check("Workshop: next week fully scheduled", c.TrackWorkshopNextWeek, v => c.TrackWorkshopNextWeek = v);

        var from = c.NextWeekReminderFromCycle;
        ImGui.SetNextItemWidth(150);
        if (ImGui.SliderInt("Remind about next week from cycle", ref from, 1, 7))
        {
            c.NextWeekReminderFromCycle = from;
            plugin.ClearCaches();
        }
        changed |= ImGui.IsItemDeactivatedAfterEdit(); // save once, when the slider is let go

        ImGui.Spacing();
        ImGui.TextUnformatted("Workshop plan");
        changed |= Check("Only plan crafts the storehouse has materials for", c.LimitPlansToStock, v => c.LimitPlansToStock = v);
        changed |= Check("Plan around the rest days set in game", c.FollowGameRestDays, v => c.FollowGameRestDays = v);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Off: Island Mammet rests on the days it thinks are weakest, and you change the rest days in game to match.");
        changed |= Check("Let Island Mammet fill the agenda (adds \"Set in agenda\" buttons)", c.AllowAgendaWrites, v => c.AllowAgendaWrites = v);
        if (c.AllowAgendaWrites)
        {
            ImGui.Indent(20);
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Amber,
                "This sends the same scheduling requests the agenda window does, so the game server sees plugin-made changes. " +
                "Third-party tools are against the game's terms of service, and anything that acts on the server carries more risk than reading. " +
                "It only fills empty days, never removes crafts, and only runs when you click.");
            ImGui.PopTextWrapPos();
            ImGui.Unindent(20);
        }

        changed |= Check("Show the Island Mammet panel beside the workshop agenda", c.ShowAgendaWidget, v => c.ShowAgendaWidget = v);

        ImGui.Spacing();
        ImGui.TextUnformatted("Needed widget");
        changed |= Check("Show the Needed widget", c.ShowNeededWidget, v => c.ShowNeededWidget = v);
        changed |= Check("Only on the island", c.NeededWidgetOnlyOnIsland, v => c.NeededWidgetOnlyOnIsland = v);
        changed |= Check("Lock widget position", c.NeededWidgetLocked, v => c.NeededWidgetLocked = v);

        ImGui.Spacing();
        ImGui.TextUnformatted("Workshop materials widget");
        changed |= Check("Show the Workshop materials widget", c.ShowPlanMaterialsWidget, v => c.ShowPlanMaterialsWidget = v);
        changed |= Check("Only on the island##planmats", c.PlanMaterialsOnlyOnIsland, v => c.PlanMaterialsOnlyOnIsland = v);
        changed |= Check("Lock widget position##planmats", c.PlanMaterialsWidgetLocked, v => c.PlanMaterialsWidgetLocked = v);

        ImGui.Spacing();
        ImGui.TextUnformatted("Reminder window");
        changed |= Check("Show reminder window", c.ShowOverlay, v => c.ShowOverlay = v);
        changed |= Check("Only while chores are open", c.OverlayOnlyWhenOpen, v => c.OverlayOnlyWhenOpen = v);
        changed |= Check("List finished chores too", c.OverlayShowDone, v => c.OverlayShowDone = v);
        changed |= Check("Warn when tomorrow's agenda differs from the plan", c.OverlayShowPlanCheck, v => c.OverlayShowPlanCheck = v);
        changed |= Check("Show rank-up material shortages", c.OverlayShowRankShortage, v => c.OverlayShowRankShortage = v);
        changed |= Check("Show \"ready to build\" (upgrades, buildings, landmarks, tools you have materials for)", c.OverlayShowBuildReady, v => c.OverlayShowBuildReady = v);
        changed |= Check("Show waiting island quests (felicitous furball etc.)", c.OverlayShowIslandQuest, v => c.OverlayShowIslandQuest = v);
        changed |= Check("Show empty building plots and landmark slots", c.OverlayShowFreeSlots, v => c.OverlayShowFreeSlots = v);
        changed |= Check("Lock position", c.OverlayLocked, v => c.OverlayLocked = v);
        var opacity = c.OverlayOpacity;
        ImGui.SetNextItemWidth(150);
        if (ImGui.SliderFloat("Background opacity", ref opacity, 0f, 1f))
            c.OverlayOpacity = opacity;
        changed |= ImGui.IsItemDeactivatedAfterEdit();
        changed |= Check("Hide in duties", c.HideInDuty, v => c.HideInDuty = v);
        changed |= Check("Hide in combat", c.HideInCombat, v => c.HideInCombat = v);
        changed |= Check("Hide in cutscenes", c.HideInCutscene, v => c.HideInCutscene = v);

        ImGui.Spacing();
        changed |= Check("Server info bar entry", c.ShowServerInfoBar, v => c.ShowServerInfoBar = v);

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Diagnostics"))
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Grey, "Raw values the plugin reads, for troubleshooting. Open the agenda on a rest day and a working day and copy this.");
            ImGui.TextUnformatted("Buildings: " + plugin.Tracker.LastBuildingDiagnostics);
            ImGui.TextUnformatted(plugin.Tracker.LastStockDiagnostics);
            ImGui.TextUnformatted(plugin.Tracker.LastToolDiagnostics);
            ImGui.TextUnformatted(plugin.Tracker.LastDemandDiagnostics);
            ImGui.TextUnformatted("Agenda: " + plugin.Tracker.LastAgendaDiagnostics);
            var ch = plugin.Character;
            if (ch != null)
                ImGui.TextUnformatted($"Workshops in use: {ch.Island.WorkshopsInUse} · built tiers: {string.Join(",", ch.Island.WorkshopLevels)} · granaries: {string.Join(",", ch.Island.GranaryLevels)}");
            ImGui.PopTextWrapPos();
            if (ImGui.SmallButton("Copy diagnostics"))
                ImGui.SetClipboardText($"Buildings: {plugin.Tracker.LastBuildingDiagnostics}{Environment.NewLine}Agenda: {plugin.Tracker.LastAgendaDiagnostics}{Environment.NewLine}{plugin.Tracker.LastStockDiagnostics}{Environment.NewLine}{plugin.Tracker.LastToolDiagnostics}{Environment.NewLine}{plugin.Tracker.LastDemandDiagnostics}");
        }

        if (changed)
        {
            c.Save();
            plugin.ClearCaches();
        }
    }

    private static bool Check(string label, bool value, Action<bool> set)
    {
        if (!ImGui.Checkbox(label, ref value))
            return false;
        set(value);
        return true;
    }
}
