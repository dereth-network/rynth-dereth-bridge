// Where a window of the sidecar's is drawn versus where it belongs, as the engine keeps its panels on the
// screen (UI/PanelPlacement's HomePlace): each window keeps a home (where it first opens, or where the player,
// or a face, last put it) and is drawn at that home pulled onto the screen, [0, display - size] on each axis.
// The pull is worked out again whenever the window's size or the display changes, always from the home, so
// it lets go once the window fits again. Pure: no ImGui.

using System;
using System.Numerics;

namespace RynthCore.Faces;

public sealed class WindowPlace
{
    private Vector2 _drawn;
    private bool _drawnKnown;

    /// <summary>The window's own spot (client px): where it first opened, or where it was last moved to.</summary>
    public Vector2 Home { get; private set; }

    /// <summary>A home has been set (a window never placed has none).</summary>
    public bool IsSet { get; private set; }

    /// <summary>Its home: where it first opens, or where something other than the player puts it.</summary>
    public void SetHome(Vector2 home)
    {
        Home = home;
        IsSet = true;
    }

    /// <summary>
    /// Before the window begins: where to put it this frame (its home, pulled onto a <paramref name="display"/>
    /// for a window of <paramref name="size"/>), or null to leave it where it is. Null without a home.
    /// </summary>
    public Vector2? Before(Vector2 size, Vector2 display)
    {
        if (!IsSet) return null;
        Vector2 want = OnScreen(Home, size, display);
        if (_drawnKnown && Near(want, _drawn)) return null;
        _drawn = want;
        _drawnKnown = true;
        return want;
    }

    /// <summary>
    /// After the window was drawn, at <paramref name="pos"/>: anywhere but where it was put is a move (the
    /// player's drag, a face's own), its new home. A window with no home yet takes this spot as its home.
    /// </summary>
    public void After(Vector2 pos)
    {
        if (!IsSet || (_drawnKnown && !Near(pos, _drawn))) SetHome(pos);
        _drawn = pos;
        _drawnKnown = true;
    }

    /// <summary>
    /// <paramref name="pos"/> pulled into [0, display - size] on each axis (0 when the window is bigger than
    /// the display); <paramref name="pos"/> itself while the display isn't known (1 px or less).
    /// </summary>
    public static Vector2 OnScreen(Vector2 pos, Vector2 size, Vector2 display)
    {
        if (display.X <= 1 || display.Y <= 1) return pos;
        return new Vector2(
            Math.Clamp(pos.X, 0, Math.Max(0, display.X - size.X)),
            Math.Clamp(pos.Y, 0, Math.Max(0, display.Y - size.Y)));
    }

    /// <summary>Within half a pixel on both axes (ImGui truncates window positions).</summary>
    public static bool Near(Vector2 a, Vector2 b) => MathF.Abs(a.X - b.X) <= 0.5f && MathF.Abs(a.Y - b.Y) <= 0.5f;
}
