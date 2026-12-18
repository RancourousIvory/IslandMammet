using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Component.GUI;
using RancourousIvory.Theme;

namespace IslandMammet;

/// <summary>
/// Small panel that appears beside the in-game workshop agenda while it's open: scan both weeks,
/// next-week status, tomorrow-vs-plan check, and (if enabled) fill empty days from the plan.
/// </summary>
public sealed unsafe class AgendaWidget : ThemedWindow
{
    private const string AgendaAddon = "MJICraftSchedule";

    private static readonly Vector4 Green = MammetTheme.Good;
    private static readonly Vector4 Amber = MammetTheme.Warn;
    private static readonly Vector4 Red = MammetTheme.Bad;
    private static readonly Vector4 Grey = MammetTheme.Muted;

    private const ImGuiWindowFlags BaseFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse |
        ImGuiWindowFlags.NoDocking;

    private readonly Plugin plugin;

    public AgendaWidget(Plugin plugin) : base("Island Mammet Agenda###IslandMammetAgenda", BaseFlags)
    {
        this.plugin = plugin;
        IsOpen = true;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
    }

    public override bool DrawConditions() =>
        plugin.Config.ShowAgendaWidget && Plugin.ClientState.IsLoggedIn && plugin.Character != null && AgendaVisible();

    public override void PreDraw()
    {
        base.PreDraw();
        BgAlpha = Math.Max(plugin.Config.OverlayOpacity, 0.75f);

        // Dock beside the agenda window: to its right if there's room, otherwise to its left, and
        // always kept on screen (the agenda is wide, so its right edge is often near the screen edge).
        var viewport = ImGuiHelpers.MainViewport;
        var panelWidth = (lastSize.X > 0 ? lastSize.X : 220 * ImGuiHelpers.GlobalScale);
        var panelHeight = lastSize.Y > 0 ? lastSize.Y : 150 * ImGuiHelpers.GlobalScale;
        Vector2 pos;
        var addon = AgendaAddonPtr();
        if (addon != null && addon->IsVisible)
        {
            var width = addon->RootNode != null ? addon->RootNode->Width * addon->Scale : 0;
            pos = new Vector2(addon->X + width + 6, addon->Y);
            if (pos.X + panelWidth > viewport.Size.X)
                pos.X = addon->X - panelWidth - 6;
        }
        else
        {
            pos = new Vector2(viewport.Size.X / 2 - panelWidth / 2, 60);
        }
        pos.X = Math.Clamp(pos.X, 0, Math.Max(0, viewport.Size.X - panelWidth));
        pos.Y = Math.Clamp(pos.Y, 0, Math.Max(0, viewport.Size.Y - panelHeight));
        Position = viewport.Pos + pos;
        PositionCondition = ImGuiCond.Always;
    }

    private Vector2 lastSize;

    public override void Draw()
    {
        var ch = plugin.Character;
        if (ch == null)
            return;
        var now = DateTime.UtcNow;
        var tracker = plugin.Tracker;

        lastSize = ImGui.GetWindowSize();
        ImGui.TextColored(Amber, "Island Mammet");

        // Scan.
        if (tracker.IsScanning)
        {
            ImGui.TextUnformatted($"Scanning… {tracker.ScanDone}/{tracker.ScanTotal}");
            ImGui.ProgressBar(tracker.ScanTotal == 0 ? 0 : tracker.ScanDone / (float)tracker.ScanTotal, new Vector2(170 * ImGuiHelpers.GlobalScale, 0), "");
        }
        else
        {
            if (!plugin.AgendaWriter.Busy)
            {
                if (ImGui.Button("Scan both weeks"))
                    tracker.StartScan();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Pages through all 14 days of the agenda so Island Mammet can record what's scheduled.");
            }
            if (tracker.ScanSkipped.Count > 0)
                ImGui.TextColored(Red, $"Couldn't load day(s) {string.Join(", ", tracker.ScanSkipped.Select(c => c < 7 ? $"C{c + 1}" : $"next C{c - 6}"))}.");
        }

        // Status.
        var nextWeek = ch.Get(Chore.WorkshopNextWeek);
        Tracker.UpdateNextWeek(ch, now);
        ImGui.TextColored(nextWeek.Ok ? Green : Amber, $"Next week: {nextWeek.Short}");

        var plan = plugin.Planner.ThisWeek;
        var tomorrow = plan?.Days.FirstOrDefault(d => d.Cycle == IslandTime.CycleNumber(now) + 1);
        if (tomorrow != null)
        {
            var match = plugin.AgendaMatches(ch, tomorrow);
            var (text, colour) = match switch
            {
                true => ("Tomorrow matches the plan", Green),
                false => ("Tomorrow differs from the plan", Red),
                _ => ("Tomorrow not checked yet", Grey),
            };
            ImGui.TextColored(colour, text);
        }

        // Fill from plan.
        if (!plugin.Config.AllowAgendaWrites)
            return;

        var writer = plugin.AgendaWriter;
        if (writer.Busy)
        {
            ImGui.TextColored(Amber, "Setting agenda…");
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop"))
                writer.Cancel();
        }
        else if (!tracker.IsScanning)
        {
            if (plugin.Planner.ThisWeek is { Days.Count: > 0 } thisWeek && ImGui.Button("Fill this week from plan"))
                writer.Start(thisWeek, thisWeek.Days, ch);
            if (plugin.Planner.NextWeek is { } next && ImGui.Button("Fill next week from plan"))
                writer.Start(next, next.Days, ch);
        }

        foreach (var line in writer.Log.TakeLast(4))
            ImGui.TextColored(line.EndsWith(": set.") ? Green : Amber, line);
    }

    private static AtkUnitBase* AgendaAddonPtr() =>
        (AtkUnitBase*)Plugin.GameGui.GetAddonByName(AgendaAddon).Address;

    /// <summary>The agenda is open if its window is visible or its agent is active (either is enough).</summary>
    private static bool AgendaVisible()
    {
        var addon = AgendaAddonPtr();
        return (addon != null && addon->IsVisible) || AgendaWriter.AgendaOpen;
    }
}
