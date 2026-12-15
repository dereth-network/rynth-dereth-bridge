// Where the player is and what the camera sees, as RynthLink wants them, and Rynth's shapes in the
// world as Dereth's batch of world drawing.
//
// Frames of reference:
//  - Dereth's place: a cell, and x (east), y (north), z (up) in meters within the cell's landblock,
//    with a heading in degrees clockwise from north.
//  - RynthLink's POSE: the same cell and offsets, with AC's rotation as a quaternion about z.
//  - RynthLink's shapes and camera: one landblock's frame with D3D axes, X east, Y up, Z north.
//  - Dereth's camera: view and projection for column vectors over the player's landblock's frame;
//    RynthLink's: one view-projection for row vectors over the D3D-axes frame.

using System;
using System.Collections.Generic;
using RemotePlugin.Sdk;
using RynthLink;

namespace RynthLinkBridge;

public readonly record struct Place(uint Cell, float X, float Y, float Z, float Heading)
{
    public uint Landblock => Cell & 0xFFFF0000;
}

public static class World
{
    /// <summary>A landblock's side in meters.</summary>
    public const float LandblockSide = 192f;

    /// <summary>The player's place from the frame facts, if the host filled it.</summary>
    public static Place? ReadPlace(PluginValue facts)
    {
        if (!facts.TryGet("player_place", out PluginValue p) || p.Kind != ValueKind.Map || p["cell"].Kind != ValueKind.Integer) return null;
        return new Place(p["cell"].AsUInt32(), F(p, "x"), F(p, "y"), F(p, "z"), F(p, "heading"));
    }

    /// <summary>AC's rotation for a heading in degrees clockwise from north: a turn about z, (w, x, y, z).</summary>
    public static (float W, float X, float Y, float Z) Rotation(float headingDegrees)
    {
        float yaw = -headingDegrees * MathF.PI / 180f;
        return (MathF.Cos(yaw / 2), 0, 0, MathF.Sin(yaw / 2));
    }

    /// <summary>
    /// RynthLink's CAMERA from the frame facts' camera: the landblock (the player's), the view-projection
    /// for row vectors over D3D axes, and the viewport's size. Null without a camera or a place.
    /// </summary>
    public static (uint Landblock, float[] Matrix, float Width, float Height)? Camera(PluginValue facts, Place? place)
    {
        if (place is not { } at) return null;
        if (!facts.TryGet("camera", out PluginValue c) || c.Kind != ValueKind.Map) return null;
        double[]? view = Matrix(c["view"]), projection = Matrix(c["projection"]);
        PluginValue vp = c["viewport"];
        if (view == null || projection == null || vp.Kind != ValueKind.Map) return null;
        float w = F(vp, "width"), h = F(vp, "height");
        if (!(w > 0 && h > 0)) return null;
        return (at.Landblock, ViewProjectionRows(view, projection), w, h);
    }

    /// <summary>
    /// (P · V · S)ᵀ, row by row, where S takes D3D axes (X east, Y up, Z north) to Dereth's (x east,
    /// y north, z up): so [x y z 1] · M is the clip position of a point in D3D axes.
    /// </summary>
    public static float[] ViewProjectionRows(double[] view, double[] projection)
    {
        var pv = new double[16];
        for (int r = 0; r < 4; r++)
        for (int c = 0; c < 4; c++)
        {
            double sum = 0;
            for (int k = 0; k < 4; k++) sum += projection[r * 4 + k] * view[k * 4 + c];
            pv[r * 4 + c] = sum;
        }
        // PV · S swaps PV's columns 1 and 2.
        var pvs = new double[16];
        for (int r = 0; r < 4; r++)
        {
            pvs[r * 4 + 0] = pv[r * 4 + 0];
            pvs[r * 4 + 1] = pv[r * 4 + 2];
            pvs[r * 4 + 2] = pv[r * 4 + 1];
            pvs[r * 4 + 3] = pv[r * 4 + 3];
        }
        var m = new float[16];
        for (int r = 0; r < 4; r++)
        for (int c = 0; c < 4; c++)
            m[r * 4 + c] = (float)pvs[c * 4 + r];
        return m;
    }

    /// <summary>
    /// DRAW3D as <c>overlay.batch</c>'s batch, in the player's landblock's frame (x east, y north,
    /// z up); null (none) for an empty one or with no place to draw them from. Points of another
    /// landblock (the player crossed an edge since) are moved into the player's.
    /// </summary>
    public static PluginValue Batch(Draw3DData d, Place? place)
    {
        if (d.Shapes.Count == 0 || d.Landblock == 0 || place is not { } at) return PluginValue.Null;
        float dx = ((int)(d.Landblock >> 24) - (int)(at.Landblock >> 24)) * LandblockSide;
        float dy = ((int)((d.Landblock >> 16) & 0xFF) - (int)((at.Landblock >> 16) & 0xFF)) * LandblockSide;
        PluginValue P(float x, float y, float z) => PluginValue.Map(("x", R(x + dx)), ("y", R(z + dy)), ("z", R(y)));
        var lines = new List<PluginValue>();
        var rings = new List<PluginValue>();
        var triangles = new List<PluginValue>();
        foreach (Shape3D s in d.Shapes)
        {
            float[] v = s.Values;
            switch (s.Kind)
            {
                case Frames.ShapeLine when lines.Count < 512:
                    lines.Add(PluginValue.Map(("from", P(v[0], v[1], v[2])), ("to", P(v[3], v[4], v[5])),
                        ("width", R(2 * v[6])), ("height", LineWall), ("color", (long)s.Argb)));
                    break;
                case Frames.ShapeRing when rings.Count < 256:
                    rings.Add(PluginValue.Map(("at", P(v[0], v[1], v[2])), ("radius", R(v[3])), ("width", R(2 * v[4])),
                        ("height", R(v[5])), ("color", (long)s.Argb)));
                    break;
                case Frames.ShapeTriangle when triangles.Count < 8192:
                    triangles.Add(PluginValue.Map(("points", PluginValue.List(P(v[0], v[1], v[2]), P(v[3], v[4], v[5]), P(v[6], v[7], v[8]))),
                        ("color", (long)s.Argb)));
                    break;
            }
        }
        return PluginValue.Map(("lines", PluginValue.List(lines)), ("rings", PluginValue.List(rings)), ("triangles", PluginValue.List(triangles)));
    }

    /// <summary>The low wall RynthCore draws along a route's line, in meters.</summary>
    public const double LineWall = 0.15;

    private static PluginValue R(float v) => Math.Round((double)(float.IsFinite(v) ? v : 0f), 3);

    private static double[]? Matrix(PluginValue m)
    {
        if (m.Kind != ValueKind.List || m.AsList().Count != 16) return null;
        var a = new double[16];
        for (int i = 0; i < 16; i++)
        {
            PluginValue n = m.AsList()[i];
            if (n.Kind is not (ValueKind.Integer or ValueKind.Number)) return null;
            a[i] = n.AsDouble();
        }
        return a;
    }

    private static float F(PluginValue m, string key) => m[key].Kind is ValueKind.Integer or ValueKind.Number ? (float)m[key].AsDouble() : 0f;
}
