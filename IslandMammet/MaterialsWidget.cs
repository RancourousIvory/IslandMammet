using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using RancourousIvory.Theme;

namespace IslandMammet;

/// <summary>
/// Compact "still short" materials widget, like ReSanctuary's todo widget. Used twice: rank-up
/// materials and workshop-plan materials. Click a gathering material to flag it on the island map.
/// </summary>
public sealed class MaterialsWidget : ThemedWindow
{
    private static readonly Vector4 Amber = MammetTheme.Warn;
    private static readonly Vector4 Grey = MammetTheme.Muted;

    /// <summary>Granary-expedition materials: can't be gathered or farmed, only brought back by the granaries.</summary>
    public static readonly Vector4 GranaryColour = MammetTheme.Info;

    private const ImGuiWindowFlags BaseFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoCollapse |
        ImGuiWindowFlags.NoDocking;

    private readonly Plugin plugin;
    private readonly string heading;
    private readonly Func<CharacterState, List<NeededRow>> rows;
    private readonly Func<Configuration, bool> enabled;
    private readonly Func<Configuration, bool> onlyOnIsland;
    private readonly Func<Configuration, bool> locked;

    public MaterialsWidget(Plugin plugin, string id, string heading, Vector2 position,
                           Func<CharacterState, List<NeededRow>> rows,
                           Func<Configuration, bool> enabled,
                           Func<Configuration, bool> onlyOnIsland,
                           Func<Configuration, bool> locked)
        : base($"{heading}###IslandMammet{id}", BaseFlags)
    {
        this.plugin = plugin;
        this.heading = heading;
        this.rows = rows;
        this.enabled = enabled;
        this.onlyOnIsland = onlyOnIsland;
        this.locked = locked;
        IsOpen = true;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        Position = position;
        PositionCondition = ImGuiCond.FirstUseEver;
    }

    public override bool DrawConditions()
    {
        var c = plugin.Config;
        if (!enabled(c) || !Plugin.ClientState.IsLoggedIn)
            return false;
        var ch = plugin.Character;
        if (ch == null || ch.Island.SeenUtc == default)
            return false;
        if (onlyOnIsland(c) && !plugin.Tracker.IsOnIsland)
            return false;
        var cond = Plugin.Condition;
        if (c.HideInDuty && (cond[ConditionFlag.BoundByDuty] || cond[ConditionFlag.BoundByDuty56] || cond[ConditionFlag.BoundByDuty95]))
            return false;
        if (c.HideInCombat && cond[ConditionFlag.InCombat])
            return false;
        if (c.HideInCutscene && (cond[ConditionFlag.OccupiedInCutSceneEvent] || cond[ConditionFlag.WatchingCutscene] || cond[ConditionFlag.WatchingCutscene78]))
            return false;
        return rows(ch).Any(r => !r.Done);
    }

    public override void PreDraw()
    {
        base.PreDraw();
        Flags = BaseFlags;
        if (locked(plugin.Config))
            Flags |= ImGuiWindowFlags.NoMove;
        BgAlpha = plugin.Config.OverlayOpacity;
    }

    public override void Draw()
    {
        var ch = plugin.Character;
        if (ch == null)
            return;

        var shortRows = rows(ch).Where(r => !r.Done).ToList();
        ImGui.TextColored(Amber, $"{heading} ({shortRows.Count})");

        foreach (var row in shortRows)
        {
            var granary = row.Source.Kind == SourceKind.Granary;
            if (granary)
                ImGui.TextColored(GranaryColour, row.Name);
            else
                ImGui.TextUnformatted(row.Name);
            ImGui.SameLine(170 * ImGuiHelpers.GlobalScale);
            ImGui.TextColored(Grey, $"{row.Have}/{row.Need}");

            var min = ImGui.GetItemRectMin() with { X = ImGui.GetWindowPos().X };
            var max = ImGui.GetItemRectMax() with { X = ImGui.GetWindowPos().X + ImGui.GetWindowWidth() };
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max))
            {
                var tip = $"{row.Left} more · {row.Source}";
                if (granary)
                    tip += Environment.NewLine + "Can't be gathered or farmed: set a granary expedition for it.";
                if (row.Source.HasLocation)
                    tip += Environment.NewLine + "Click: flag on map";
                ImGui.SetTooltip(tip);
                if (row.Source.HasLocation && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    plugin.FlagOnMap(row.Source);
            }
        }
    }
}
