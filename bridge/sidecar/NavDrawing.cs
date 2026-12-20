// ============================================================================
//  rynth-sidecar - NavDrawing.cs
//  What the plugins draw in the 3-D world through the Nav3D slots, carried to the host as the
//  contract's batch of world drawing (overlay.batch, Lua's draw.batch): the frame the headless
//  host committed after the plugins' tick (HostContext.Draw3DCommit), sent whenever it changed,
//  replacing the one before.
//
//  The engine's frame is in its D3D order (X east, Y up, Z north) in the player's landblock, a
//  thickness either side of a line or a circle, colours ARGB; the contract's points are the
//  player's landblock's { x (east), y (north), z (up) }, a band's whole width, colours 0xAARRGGBB.
//  A line's low wall is the engine's (0.15 m); a ring's is its own.
// ============================================================================

using System.Buffers.Binary;
using RemotePlugin.Sdk;
using RynthCore.Headless.Host;

namespace RynthSidecar;

/// <summary>A line through the world, in the engine's frame and order (X east, Y up, Z north), its thickness either side.</summary>
public readonly record struct DrawnLine(float X1, float Y1, float Z1, float X2, float Y2, float Z2, float Thickness, uint Color);

/// <summary>A ring on the ground (a circle with a low wall), in the engine's frame.</summary>
public readonly record struct DrawnRing(float X, float Y, float Z, float Radius, float Thickness, float Height, uint Color);

/// <summary>A filled triangle, in the engine's frame.</summary>
public readonly record struct DrawnTriangle(float X1, float Y1, float Z1, float X2, float Y2, float Z2, float X3, float Y3, float Z3, uint Color);

/// <summary>One committed frame of the plugins' world drawing.</summary>
public sealed record DrawnFrame(IReadOnlyList<DrawnLine> Lines, IReadOnlyList<DrawnRing> Rings, IReadOnlyList<DrawnTriangle> Triangles)
{
    public bool IsEmpty => Lines.Count == 0 && Rings.Count == 0 && Triangles.Count == 0;

    /// <summary>
    /// The host's committed set (Draw3DCommit's body: the landblock, the count, then each shape: its kind, its colour and
    /// its numbers); null for a body that doesn't read.
    /// </summary>
    public static DrawnFrame? Read(ReadOnlySpan<byte> body)
    {
        if (body.Length < 8) return null;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4));
        var lines = new List<DrawnLine>();
        var rings = new List<DrawnRing>();
        var triangles = new List<DrawnTriangle>();
        int at = 8;
        for (uint i = 0; i < count; i++)
        {
            if (at + 5 > body.Length) return null;
            byte kind = body[at];
            uint argb = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(at + 1));
            int n = kind switch { HostContext.ShapeLine => 7, HostContext.ShapeRing => 6, HostContext.ShapeTriangle => 9, _ => -1 };
            if (n < 0 || at + 5 + 4 * n > body.Length) return null;
            var f = new float[n];
            for (int k = 0; k < n; k++) f[k] = BinaryPrimitives.ReadSingleLittleEndian(body.Slice(at + 5 + 4 * k));
            at += 5 + 4 * n;
            switch (kind)
            {
                case HostContext.ShapeLine: lines.Add(new DrawnLine(f[0], f[1], f[2], f[3], f[4], f[5], f[6], argb)); break;
                case HostContext.ShapeRing: rings.Add(new DrawnRing(f[0], f[1], f[2], f[3], f[4], f[5], argb)); break;
                default: triangles.Add(new DrawnTriangle(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], argb)); break;
            }
        }
        return new DrawnFrame(lines, rings, triangles);
    }
}

public sealed class NavDrawing
{
    /// <summary>The wall the engine draws along a line, metres.</summary>
    public const float LineWall = 0.15f;

    private readonly Action<string, PluginValue, Action<CallResult>> _call;
    private int _sent;

    /// <summary>The frames sent.</summary>
    public int Sent => _sent;

    /// <summary>Called with one line when the host refuses a batch.</summary>
    public Action<string>? Log { get; set; }

    /// <param name="call">A call of the contract, its answer handed back on the frame thread.</param>
    public NavDrawing(Action<string, PluginValue, Action<CallResult>> call) => _call = call;

    /// <summary>After the plugins' tick: the frame the host committed to the client, if it changed since the last sent.</summary>
    public void Send(HostContext host)
    {
        host.Draws3D = true;
        if (host.Draw3DCommit() is not { } body) return;
        if (DrawnFrame.Read(body) is not { } frame)
        {
            Log?.Invoke($"[draw] the plugins' world drawing didn't read ({body.Length} bytes)");
            return;
        }
        Send(frame);
    }

    /// <summary>A frame to the host, replacing the one before.</summary>
    public void Send(DrawnFrame frame)
    {
        _sent++;
        _call("overlay.batch", PluginValue.Map(("batch", Batch(frame))), res =>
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
