using System;
using RemotePlugin.Sdk;
using RynthLink;
using RynthLinkBridge;
using Xunit;

namespace RynthLinkBridge.Tests;

public class WorldTests
{
    [Fact]
    public void The_camera_maps_a_point_in_D3D_axes_where_Dereths_matrices_map_it()
    {
        var rng = new Random(1851);
        double[] view = new double[16], projection = new double[16];
        for (int i = 0; i < 16; i++) { view[i] = rng.NextDouble() * 2 - 1; projection[i] = rng.NextDouble() * 2 - 1; }
        float[] m = World.ViewProjectionRows(view, projection);
        // A point: east 10, north 20, up 3.
        double[] ac = { 10, 20, 3, 1 };
        var clip = new double[4];
        for (int r = 0; r < 4; r++)
        {
            double v = 0;
            for (int k = 0; k < 4; k++) v += view[r * 4 + k] * ac[k];
            clip[r] = v;
        }
        var pv = new double[4];
        for (int r = 0; r < 4; r++) { double s = 0; for (int k = 0; k < 4; k++) s += projection[r * 4 + k] * clip[k]; pv[r] = s; }
        // The same point in D3D axes (X east, Y up, Z north), as a row vector times m.
        double[] d3d = { 10, 3, 20, 1 };
        for (int c = 0; c < 4; c++)
        {
            double s = 0;
            for (int k = 0; k < 4; k++) s += d3d[k] * m[k * 4 + c];
            Assert.Equal(pv[c], s, 3);
        }
    }

    [Fact]
    public void A_heading_is_a_turn_about_up()
    {
        var (w, x, y, z) = World.Rotation(90);
        Assert.Equal(Math.Cos(-Math.PI / 4), w, 5);
        Assert.Equal(0, x);
        Assert.Equal(0, y);
        Assert.Equal(Math.Sin(-Math.PI / 4), z, 5);
    }

    [Fact]
    public void Shapes_swap_to_north_and_up_and_move_into_the_players_landblock()
    {
        var d = new Draw3DData { Landblock = 0xBB670000 };
        d.Shapes.Add(new Shape3D(Frames.ShapeRing, 0xFF00FF00, new[] { 10f, 2f, 30f, 3f, 0.1f, 1f }));
        PluginValue batch = World.Batch(d, new Place(0xBB660016, 0, 0, 0, 0));
        PluginValue at = Assert.Single(batch["rings"].AsList())["at"];
        Assert.Equal(10, at["x"].AsDouble());
        Assert.Equal(30 + World.LandblockSide, at["y"].AsDouble());
        Assert.Equal(2, at["z"].AsDouble());
        Assert.True(World.Batch(new Draw3DData(), new Place(0xBB660016, 0, 0, 0, 0)).IsNull);
    }
}
