using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using RancourousIvory.Theme;

namespace IslandMammet;

/// <summary>
/// Small borderless always-visible list of open island chores, in the style of Accountant's timer windows.
/// Left-click a row to open the full checklist, right-click to tick it off for today.
/// </summary>
public sealed class ReminderWindow : ThemedWindow
{
    private static readonly Vector4 Green = MammetTheme.Good;
    private static readonly Vector4 Amber = MammetTheme.Warn;
    private static readonly Vector4 Grey = MammetTheme.Muted;

    private const ImGuiWindowFlags BaseFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse |
        ImGuiWindowFlags.NoDocking;

    private readonly Plugin plugin;
    private readonly MainWindow mainWindow;

    /// <summary>Hidden with the × button until this island day ends (or you leave the island).</summary>
    public DateTime? DismissedForDay { get; set; }

    public ReminderWindow(Plugin plugin, MainWindow mainWindow) : base("Island Chores###IslandMammetReminder", BaseFlags)
    {
        this.plugin = plugin;
        this.mainWindow = mainWindow;
        IsOpen = true;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        Position = new Vector2(80, 300);
        PositionCondition = ImGuiCond.FirstUseEver;
    }

    public override bool DrawConditions()
    {
        var c = plugin.Config;
        if (!c.ShowOverlay || !Plugin.ClientState.IsLoggedIn)
            return false;

        var ch = plugin.Character;
        if (ch == null)
            return false;

        var now = DateTime.UtcNow;
        if (DismissedForDay == IslandTime.DayStart(now))
            return false;

        var cond = Plugin.Condition;
        if (c.HideInDuty && (cond[ConditionFlag.BoundByDuty] || cond[ConditionFlag.BoundByDuty56] || cond[ConditionFlag.BoundByDuty95]))
            return false;
        if (c.HideInCombat && cond[ConditionFlag.InCombat])
            return false;
        if (c.HideInCutscene && (cond[ConditionFlag.OccupiedInCutSceneEvent] || cond[ConditionFlag.WatchingCutscene] || cond[ConditionFlag.WatchingCutscene78]))
            return false;

        return !c.OverlayOnlyWhenOpen || plugin.OpenChores(ch, now).Count > 0 || plugin.Warnings(ch, now).Count > 0;
    }

    public override void PreDraw()
    {
        base.PreDraw();
        Flags = BaseFlags;
        if (plugin.Config.OverlayLocked)
            Flags |= ImGuiWindowFlags.NoMove;
        BgAlpha = plugin.Config.OverlayOpacity;
    }

    public override void Draw()
    {
        var ch = plugin.Character;
        if (ch == null)
            return;

        var now = DateTime.UtcNow;
        var open = plugin.OpenChores(ch, now);

        // Header: title, reset countdown, dismiss button.
        ImGui.TextColored(open.Count == 0 ? Green : Amber, open.Count == 0 ? "Island ✓" : $"Island chores ({open.Count})");
        ImGui.SameLine();
        ImGui.TextColored(Grey, $"reset {IslandTime.Until(now, IslandTime.NextDayStart(now))}");
        ImGui.SameLine();
        if (ImGui.SmallButton("×"))
            DismissedForDay = IslandTime.DayStart(now);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hide until the next island day, or until you leave the island.");

        foreach (var chore in Plugin.AllChores)
        {
            if (!plugin.Config.IsTracked(chore) || !plugin.IsDue(chore, now))
                continue;

            var isOpen = open.Contains(chore);
            if (!isOpen && !plugin.Config.OverlayShowDone)
                continue;

            var state = ch.Get(chore);
            var stale = chore != Chore.WorkshopNextWeek && state.LastSeenUtc < IslandTime.DayStart(now);
            var status = !isOpen ? "done"
                : stale ? "not checked"
                : string.IsNullOrEmpty(state.Short) ? "open" : state.Short;

            ImGui.TextColored(isOpen ? Amber : Green, isOpen ? "●" : "✓");
            ImGui.SameLine();
            ImGui.TextUnformatted(ShortLabel(chore));
            ImGui.SameLine(150 * ImGuiHelpers.GlobalScale);
            ImGui.TextColored(Grey, status);

            // Make the whole row clickable.
            var min = ImGui.GetItemRectMin() with { X = ImGui.GetWindowPos().X };
            var max = ImGui.GetItemRectMax() with { X = ImGui.GetWindowPos().X + ImGui.GetWindowWidth() };
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max))
            {
                ImGui.SetTooltip(plugin.Explain(ch, chore, now) + "\n\nLeft-click: open checklist\nRight-click: mark done");
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    mainWindow.IsOpen = true;
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                    plugin.MarkDone(chore, isOpen);
            }
        }

        DrawWarnings(ch, now);
    }

    private void DrawWarnings(CharacterState ch, DateTime now)
    {
        foreach (var (label, status, tooltip) in plugin.Warnings(ch, now))
        {
            ImGui.TextColored(Amber, "▲");
            ImGui.SameLine();
            ImGui.TextUnformatted(label);
            ImGui.SameLine(150 * ImGuiHelpers.GlobalScale);
            ImGui.TextColored(Grey, status);

            var min = ImGui.GetItemRectMin() with { X = ImGui.GetWindowPos().X };
            var max = ImGui.GetItemRectMax() with { X = ImGui.GetWindowPos().X + ImGui.GetWindowWidth() };
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max))
            {
                ImGui.SetTooltip(tooltip + Environment.NewLine + Environment.NewLine + "Left-click: open Island Mammet");
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    mainWindow.IsOpen = true;
            }
        }
    }

    private static string ShortLabel(Chore chore) => chore switch
    {
        Chore.Pasture => "Animals",
        Chore.Cropland => "Garden",
        Chore.Granary => "Expeditions",
        Chore.WorkshopCheck => "Workshop",
        Chore.WorkshopNextWeek => "Next week agenda",
        _ => chore.ToString(),
    };
}
