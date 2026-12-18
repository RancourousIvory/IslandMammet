// Mammet theme: the shared look of the RancourousIvory plugins.
// This file is identical in every plugin. Edit the master copy and copy it into each plugin's UI folder
// so they stay in step (the namespace is fixed on purpose, so the file needs no per-plugin changes).
//
// Ivory text and brass accents on a deep slate background, with soft rounding.
// Status colours are tuned to stay readable on the dark background and to differ in brightness
// as well as hue, so done / warning / problem still read apart for colour-blind players.

using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace RancourousIvory.Theme;

public static class MammetTheme
{
    /// <summary>Turn the theme off to get Dalamud's default look (wire this to a setting).</summary>
    public static bool Enabled = true;

    // Text
    public static readonly Vector4 Text = Rgb(0xEDE6D6);        // ivory
    public static readonly Vector4 Muted = Rgb(0x9A958A);       // warm grey: secondary text, done items
    public static readonly Vector4 Disabled = Rgb(0x6B675F);

    // Status
    public static readonly Vector4 Good = Rgb(0x8CCB8F);        // sage green: done, owned, profitable
    public static readonly Vector4 Warn = Rgb(0xE6B455);        // amber: needs attention soon
    public static readonly Vector4 Bad = Rgb(0xE8806F);         // coral: blocked, missing, loss
    public static readonly Vector4 Info = Rgb(0x86B3E3);        // steel blue: neutral information, links
    public static readonly Vector4 Accent = Rgb(0xD4AF66);      // brass: titles, highlights, "you are here"
    public static readonly Vector4 Soft = Rgb(0xB9CDB0);        // pale sage: "nice to have" next to Good

    // Surfaces
    public static readonly Vector4 WindowBg = Rgba(0x1A1C23, 0.96f);
    public static readonly Vector4 ChildBg = Rgba(0x20232B, 0.0f);
    public static readonly Vector4 PopupBg = Rgba(0x1E2028, 0.98f);
    public static readonly Vector4 Frame = Rgb(0x2A2E39);
    public static readonly Vector4 FrameHover = Rgb(0x343947);
    public static readonly Vector4 FrameActive = Rgb(0x3D4354);
    public static readonly Vector4 TitleBg = Rgb(0x1F222A);
    public static readonly Vector4 TitleBgActive = Rgb(0x2A2E39);
    public static readonly Vector4 Border = Rgba(0xD4AF66, 0.28f);
    public static readonly Vector4 Separator = Rgba(0xD4AF66, 0.22f);
    public static readonly Vector4 BrassDim = Rgba(0xD4AF66, 0.45f);
    public static readonly Vector4 BrassHover = Rgba(0xD4AF66, 0.65f);
    public static readonly Vector4 BrassActive = Rgba(0xB8924A, 0.85f);
    public static readonly Vector4 HeaderBg = Rgba(0xD4AF66, 0.16f);
    public static readonly Vector4 HeaderHover = Rgba(0xD4AF66, 0.26f);
    public static readonly Vector4 HeaderActive = Rgba(0xD4AF66, 0.36f);
    public static readonly Vector4 TableHeader = Rgb(0x262A34);
    public static readonly Vector4 TableRowAlt = Rgba(0xEDE6D6, 0.035f);
    public static readonly Vector4 TableBorder = Rgba(0xD4AF66, 0.18f);

    private const int ColourCount = 33;
    private const int VarCount = 10;

    /// <summary>Pushes the theme; dispose to pop. Use around a window's Draw, or let ThemedWindow do it.</summary>
    public static IDisposable Push()
    {
        if (!Enabled)
            return Nothing.Instance;

        ImGui.PushStyleColor(ImGuiCol.Text, Text);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, Disabled);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, WindowBg);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ChildBg);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, PopupBg);
        ImGui.PushStyleColor(ImGuiCol.Border, Border);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Frame);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, FrameHover);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, FrameActive);
        ImGui.PushStyleColor(ImGuiCol.TitleBg, TitleBg);
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, TitleBgActive);
        ImGui.PushStyleColor(ImGuiCol.TitleBgCollapsed, TitleBg);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Accent);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, BrassDim);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Accent);
        ImGui.PushStyleColor(ImGuiCol.Button, Frame);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, BrassDim);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, BrassActive);
        ImGui.PushStyleColor(ImGuiCol.Header, HeaderBg);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, HeaderHover);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, HeaderActive);
        ImGui.PushStyleColor(ImGuiCol.Separator, Separator);
        ImGui.PushStyleColor(ImGuiCol.Tab, Frame);
        ImGui.PushStyleColor(ImGuiCol.TabHovered, BrassHover);
        ImGui.PushStyleColor(ImGuiCol.TabActive, BrassDim);
        ImGui.PushStyleColor(ImGuiCol.TabUnfocused, Frame);
        ImGui.PushStyleColor(ImGuiCol.TabUnfocusedActive, HeaderActive);
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, Accent);
        ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, TableHeader);
        ImGui.PushStyleColor(ImGuiCol.TableBorderStrong, TableBorder);
        ImGui.PushStyleColor(ImGuiCol.TableBorderLight, TableBorder);
        ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, TableRowAlt);
        ImGui.PushStyleColor(ImGuiCol.ResizeGrip, Border);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 4f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 4f);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 3f);
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 4f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(7f, 4f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f, 5f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f, 8f));

        return Popper.Instance;
    }

    /// <summary>A section heading in brass with a faint rule under it.</summary>
    public static void Heading(string text)
    {
        ImGui.TextColored(Accent, text);
        ImGui.Separator();
    }

    /// <summary>A brass-on-slate progress bar (0..1) with an optional overlay label.</summary>
    public static void Progress(float fraction, Vector2 size, string? label = null)
    {
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, fraction >= 1f ? Good : Accent);
        ImGui.ProgressBar(Math.Clamp(fraction, 0f, 1f), size, label ?? string.Empty);
        ImGui.PopStyleColor();
    }

    private static Vector4 Rgb(uint rgb) => Rgba(rgb, 1f);

    private static Vector4 Rgba(uint rgb, float a) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, a);

    private sealed class Popper : IDisposable
    {
        public static readonly Popper Instance = new();

        public void Dispose()
        {
            ImGui.PopStyleVar(VarCount);
            ImGui.PopStyleColor(ColourCount);
        }
    }

    private sealed class Nothing : IDisposable
    {
        public static readonly Nothing Instance = new();
        public void Dispose() { }
    }
}

/// <summary>
/// A Dalamud window drawn in the Mammet theme. The theme is pushed in PreDraw (so it also styles the title bar
/// and window background) and popped in PostDraw. Subclasses that override PreDraw/PostDraw must call base.
/// </summary>
public abstract class ThemedWindow : Window
{
    private IDisposable? theme;

    protected ThemedWindow(string name, ImGuiWindowFlags flags = ImGuiWindowFlags.None, bool forceMainWindow = false)
        : base(name, flags, forceMainWindow)
    {
    }

    public override void PreDraw()
    {
        base.PreDraw();
        theme = MammetTheme.Push();
    }

    public override void PostDraw()
    {
        theme?.Dispose();
        theme = null;
        base.PostDraw();
    }
}
