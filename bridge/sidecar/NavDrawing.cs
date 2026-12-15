// ============================================================================
//  rynth-sidecar - NavDrawing.cs
//  What the plugins draw in the 3-D world through the Nav3D slots, carried to the host as the
//  contract's batch of world drawing (overlay.batch, Lua's draw.batch): the frame the headless
//  host committed after the plugins' tick, sent whenever it changed, replacing the one before.
//
//  The engine's frame is in its D3D order (X east, Y up, Z north) in the player's landblock, a
//  thickness either side of a line or a circle, colours ARGB; the contract's points are the
//  player's landblock's { x (east), y (north), z (up) }, a band's whole width, colours 0xAARRGGBB.
//  A line's low wall is the engine's (0.15 m); a ring's is its own.
// ============================================================================

using RemotePlugin.Sdk;
using RynthCore.Headless.Host;

namespace RynthSidecar;

public sealed class NavDrawing
{
    /// <summary>The wall the engine draws along a line, metres.</summary>
    public const float LineWall = 0.15f;

    private readonly Action<string, PluginValue, Action<CallResult>> _call;
    private int _sent;

    /// <summary>Called with one line when the host refuses a batch.</summary>
    public Action<string>? Log { get; set; }

    /// <param name="call">A call of the contract, its answer handed back on the frame thread.</param>
    public NavDrawing(Action<string, PluginValue, Action<CallResult>> call) => _call = call;

    /// <summary>After the plugins' tick: the committed frame to the host, if it changed since the last sent.</summary>
    public void Send(WorldDrawing drawing)
    {
        if (drawing.Version == _sent) return;
        _sent = drawing.Version;
        _call("overlay.batch", PluginValue.Map(("batch", Batch(drawing.Ready))), res =>
        {
            if (!res.IsOk) Log?.Invoke($"[draw] the host refused the plugins' world drawing: {res.ErrorKind} {res.ErrorText}");
        });
    }

    /// <summary>The frame as the contract's batch; nil for one with nothing in it.</summary>
    public static PluginValue Batch(DrawnFrame f)
    {
        if (f.IsEmpty) return PluginValue.Null;
        static PluginValue At(float x, float y, float z) =>
            PluginValue.Map(("x", PluginValue.From((double)x)), ("y", PluginValue.From((double)z)), ("z", PluginValue.From((double)y)));
        static PluginValue N(float v) => PluginValue.From((double)v);
        static PluginValue C(uint argb) => PluginValue.From((long)argb);
        var lines = f.Lines.Select(l => PluginValue.Map(
            ("from", At(l.X1, l.Y1, l.Z1)), ("to", At(l.X2, l.Y2, l.Z2)),
            ("width", N(2 * l.Thickness)), ("height", N(LineWall)), ("color", C(l.Color))));
        var rings = f.Rings.Select(r => PluginValue.Map(
            ("at", At(r.X, r.Y, r.Z)), ("radius", N(r.Radius)), ("width", N(2 * r.Thickness)),
            ("height", N(r.Height)), ("color", C(r.Color))));
        var triangles = f.Triangles.Select(t => PluginValue.Map(
            ("points", PluginValue.List(At(t.X1, t.Y1, t.Z1), At(t.X2, t.Y2, t.Z2), At(t.X3, t.Y3, t.Z3))),
            ("color", C(t.Color))));
        return PluginValue.Map(
            ("lines", PluginValue.List(lines)), ("rings", PluginValue.List(rings)), ("triangles", PluginValue.List(triangles)));
    }
}
