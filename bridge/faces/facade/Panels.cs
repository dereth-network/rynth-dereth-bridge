// The windows a host draws for its plugins, sized as RynthCore sizes its panels: each window's own text size
// (PanelTextScale) and the size a self-drawn window draws at (PanelDrawScale), as the API table's PanelTextSize and
// PanelScale (v90) answer them (Plugins/UiKit.cs), and the fonts baked at those sizes (ImGuiFonts), re-baked
// before a frame when one changes.

using System;
using System.Collections.Generic;
using ImGuiNET;
using RynthCore.Engine.ImGuiBackend;
using RynthCore.Engine.UI;

namespace RynthCore.Faces;

public static partial class FacesHost
{
    /// <summary>
    /// Steps the window <paramref name="title"/>'s own text size by <paramref name="delta"/> (0 asks) and answers it
    /// as a percentage of normal (100 to 250).
    /// </summary>
    public static int PanelTextSize(string title, int delta)
    {
        int step = PanelTextScale.Get(title);
        if (delta != 0)
        {
            step = Math.Clamp(step + Math.Clamp(delta, -10, 10), 0, PanelTextScale.SizeNames.Length - 1);
            PanelTextScale.SetForWindow(title, step);
        }
        return (int)MathF.Round(PanelTextScale.Factor(step) * 100f);
    }

    /// <summary>
    /// The size the window <paramref name="title"/> draws itself at, in percent of normal: <paramref name="percent"/>
    /// 0 asks, -1 goes back to following the text size, 30-250 sets it. Answers it now (0 follows the text size).
    /// </summary>
    public static int PanelScale(string title, int percent)
    {
        if (percent == -1) PanelDrawScale.Set(title, 0);
        else if (percent > 0) PanelDrawScale.Set(title, percent);
        return PanelDrawScale.Get(title);
    }

    /// <summary>
    /// The window's text size factor (1 at normal): with the faces' fonts (<paramref name="baked"/>), at the size they
    /// are baked for, as the engine fits a window to the text it draws.
    /// </summary>
    public static float PanelTextFactor(string title, bool baked)
    {
        int step = PanelTextScale.Get(title);
        return PanelTextScale.Factor(baked ? ImGuiFonts.BakedStepNear(step) : step);
    }

    /// <summary>
    /// Before a window's body, with the faces' fonts: the fonts at its size (its draw size if it is drawn at one and
    /// <paramref name="drawScale"/>, else its text size) while it draws. Pair with <see cref="PopPanelFont"/>.
    /// </summary>
    public static void PushPanelFont(string title, bool drawScale)
    {
        _panelFontSteps.Push(ImGuiFonts.CurrentStep);
        int step = PanelTextScale.Get(title);
        if (drawScale && PanelDrawScale.Get(title) is > 0 and int pct) step = PanelDrawScale.FontStep(pct, FontScale);
        ImGuiFonts.CurrentStep = ImGuiFonts.BakedStepNear(step);
        ImGui.PushFont(ImGuiFonts.Get(UiFont.Ui11));
    }

    /// <inheritdoc cref="PushPanelFont"/>
    public static void PopPanelFont()
    {
        ImGui.PopFont();
        ImGuiFonts.CurrentStep = _panelFontSteps.Count > 0 ? _panelFontSteps.Pop() : 0;
    }

    private static readonly Stack<int> _panelFontSteps = new();

    /// <summary>
    /// Before the frame, in the faces' context: a re-bake of the fonts started when a size changed, or swapped in when
    /// done. True when the atlas changed and the host uploads it again.
    /// </summary>
    public static bool PumpFonts() => ImGuiFonts.PumpRebuild(ImGui.GetIO(), FontScale, out _);
}
