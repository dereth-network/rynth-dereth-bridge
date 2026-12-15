using System;
using System.Buffers.Binary;
using RemotePlugin.Sdk;
using RynthLink;
using RynthLinkBridge;
using Xunit;

namespace RynthLinkBridge.Tests;

public class PanelsTests
{
    private static Panels Screen(float w, float h, float scale)
    {
        var p = new Panels();
        p.Screen(PluginValue.Map(("width", (double)w), ("height", (double)h), ("scale", (double)scale)));
        return p;
    }

    private static UiFrameData OneTriangle(float x, float y, ulong texture)
    {
        var vertices = new byte[3 * UiDrawList.VertexSize];
        for (int i = 0; i < 3; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(i * 20), x + i);
            BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(i * 20 + 4), y + i);
            vertices[i * 20 + 19] = 255;
        }
        var indices = new byte[6];
        for (int i = 0; i < 3; i++) BinaryPrimitives.WriteUInt16LittleEndian(indices.AsSpan(i * 2), (ushort)i);
        var frame = new UiFrameData { WantKeyboard = true };
        frame.Lists.Add(new UiDrawList
        {
            VertexCount = 3, IndexCount = 3, Vertices = vertices, Indices = indices,
            Commands = new[] { new UiCommand(0, 0, 400, 300, texture, 0, 0, 3) },
        });
        return frame;
    }

    [Fact]
    public void A_frame_is_one_window_over_the_area_with_its_indices_widened()
    {
        Panels p = Screen(800, 600, 1);
        PluginValue args = p.Frame(OneTriangle(10, 20, 1));
        PluginValue window = Assert.Single(args["frame"]["windows"].AsList());
        Assert.Equal(Panels.WindowId, window["id"].AsInt64());
        Assert.Equal(800, window["rect"][2].AsDouble());
        Assert.True(window["captures"]["pointer"].AsBool());
        Assert.True(window["captures"]["keyboard"].AsBool());
        ReadOnlyMemory<byte> data = args["data"].AsBytes();
        PluginValue list = Assert.Single(window["lists"].AsList());
        Assert.Equal(12, list["indices"]["len"].AsInt64());
        int at = (int)list["indices"]["at"].AsInt64();
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(data.Span.Slice(at + 8)));
        PluginValue command = Assert.Single(list["commands"].AsList());
        Assert.Equal(1, command["texture"].AsInt64());
        Assert.Equal(3, command["count"].AsInt64());
    }

    [Fact]
    public void At_a_scale_Rynths_pixels_become_logical_ones()
    {
        Panels p = Screen(800, 600, 2);
        Assert.Equal((1600f, 1200f, 2f, true), p.View());
        PluginValue args = p.Frame(OneTriangle(100, 50, 1));
        PluginValue window = args["frame"]["windows"][0];
        int at = (int)window["lists"][0]["vertices"]["at"].AsInt64();
        Assert.Equal(50f, BinaryPrimitives.ReadSingleLittleEndian(args["data"].AsBytes().Span.Slice(at)));
        Assert.Equal(200, window["lists"][0]["commands"][0]["clip"][2].AsDouble());
    }

    [Fact]
    public void Rynths_textures_get_small_numbers_of_the_bridges_own()
    {
        var p = new Panels();
        long icon = p.TextureFor(0x1_0000_0001UL);
        Assert.Equal(icon, p.TextureFor(0x1_0000_0001UL));
        Assert.NotEqual(1, icon);
        Assert.Equal(1, p.TextureFor(1));
        Assert.Equal(icon, p.Released(0x1_0000_0001UL));
        Assert.Null(p.Released(0x1_0000_0001UL));
    }

    [Fact]
    public void Hidden_panels_send_no_windows()
    {
        Panels p = Screen(800, 600, 1);
        p.Visible = false;
        Assert.Empty(p.Frame(OneTriangle(1, 1, 1))["frame"]["windows"].AsList());
    }

    [Theory]
    [InlineData("a", 0x41)]
    [InlineData("z", 0x5A)]
    [InlineData("7", 0x37)]
    [InlineData("f12", 0x7B)]
    [InlineData("keypad_3", 0x63)]
    [InlineData("enter", 0x0D)]
    [InlineData("page_down", 0x22)]
    [InlineData("ctrl", 0x11)]
    public void Dereths_key_names_are_windows_virtual_keys(string name, int vk)
    {
        Assert.Equal(vk, Panels.VirtualKey(name));
    }
}
