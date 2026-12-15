// ImGui's draw data as the host's frame of the plugin's own windows: each draw list one window.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ImGuiNET;
using RemotePlugin.Sdk;

namespace RemotePlugin.ImGui;

/// <summary>A frame for <c>ui.immediate.frame</c>: its value and the bytes its ranges name.</summary>
public sealed record EncodedFrame(PluginValue Frame, byte[] Data);

/// <summary>What the encoder needs of ImGui beyond the draw data.</summary>
public readonly record struct EncodeState(
    bool WantKeyboard,
    bool WantText,
    string Cursor,
    float[]? TextRect);

/// <summary>
/// Turns ImGui's draw data into a frame. Each draw list is one window: its rectangle what each of its
/// commands draws, cut to that command's clip and to the display (ImGui draws a window's frame under a
/// clip of the whole display, so the clips alone would make every window as large as the screen, and
/// a widget wider than its window is clipped to it, so its vertices alone would widen the window),
/// its number a hash of the ImGui window that owns it (so it
/// stays the same when ImGui restacks its windows), its vertices copied as they are (ImGui's vertex
/// is the frame's: position, texture coordinates, then the color's four bytes), its 16-bit indices
/// widened. Every window takes the pointer, except tooltips and the windows the caller names;
/// keyboard and text follow ImGui's wants (the host asks them of the focused window only).
/// </summary>
public static class FrameEncoder
{
    /// <summary>The bytes of one vertex, ImGui's and the frame's alike.</summary>
    public const int VertexBytes = 20;

    /// <summary>
    /// How far a window's vertices may stray past a whole pixel and still be within it. ImGui's line
    /// normals come from an approximate reciprocal square root, whose result differs between processors,
    /// so the antialiased edge round a window lands up to a few ten-thousandths of a pixel either side of
    /// the pixel; a sixty-fourth of a pixel covers nothing visible.
    /// </summary>
    public const float EdgeSlack = 1f / 64;

    public static unsafe EncodedFrame Encode(
        ImDrawDataPtr drawData,
        EncodeState state,
        Func<IntPtr, uint> texture,
        ISet<string>? clickThrough = null)
    {
        if (sizeof(ImDrawVert) != VertexBytes)
        {
            throw new InvalidOperationException($"an ImGui vertex is {sizeof(ImDrawVert)} bytes, not {VertexBytes}");
        }
        var display = drawData.DisplaySize;
        var origin = drawData.DisplayPos;
        var data = new List<byte>();
        var windows = new List<PluginValue>();
        var ids = new HashSet<uint>();
        for (int n = 0; n < drawData.CmdListsCount; n++)
        {
            var list = drawData.CmdLists[n];
            string owner = list._OwnerName.Data == null ? $"##list{n}" : list._OwnerName.ToString();
            var commands = new List<PluginValue>();
            // The window's rect: what each command draws, cut to that command's clip. A widget wider than its
            // window is clipped to it, and so is its part of the rect; the window's own background is drawn
            // under a clip as wide as the display, and covers the window.
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            var verts = new ReadOnlySpan<ImDrawVert>((void*)list.VtxBuffer.Data, list.VtxBuffer.Size);
            var listIndices = new ReadOnlySpan<ushort>((void*)list.IdxBuffer.Data, list.IdxBuffer.Size);
            for (int c = 0; c < list.CmdBuffer.Size; c++)
            {
                var cmd = list.CmdBuffer[c];
                if (cmd.UserCallback != IntPtr.Zero || cmd.ElemCount == 0)
                {
                    continue;
                }
                var clip = cmd.ClipRect;
                float l = Math.Max(clip.X - origin.X, 0), t = Math.Max(clip.Y - origin.Y, 0);
                float r = Math.Min(clip.Z - origin.X, display.X), b = Math.Min(clip.W - origin.Y, display.Y);
                if (r <= l || b <= t)
                {
                    continue;
                }
                float vx0 = float.MaxValue, vy0 = float.MaxValue, vx1 = float.MinValue, vy1 = float.MinValue;
                for (long i = cmd.IdxOffset, end = Math.Min(cmd.IdxOffset + cmd.ElemCount, listIndices.Length); i < end; i++)
                {
                    long at = listIndices[(int)i] + cmd.VtxOffset;
                    if (at >= verts.Length)
                    {
                        continue;
                    }
                    var p = verts[(int)at].pos;
                    vx0 = Math.Min(vx0, p.X - origin.X);
                    vy0 = Math.Min(vy0, p.Y - origin.Y);
                    vx1 = Math.Max(vx1, p.X - origin.X);
                    vy1 = Math.Max(vy1, p.Y - origin.Y);
                }
                // Out to whole pixels, but a bound within EdgeSlack of one is that pixel: ImGui's antialiased
                // edges land a hair either side of it, by an amount that differs between processors.
                float cl = Math.Max(l, (float)Math.Floor(vx0 + EdgeSlack)), ct = Math.Max(t, (float)Math.Floor(vy0 + EdgeSlack));
                float cr = Math.Min(r, (float)Math.Ceiling(vx1 - EdgeSlack)), cb = Math.Min(b, (float)Math.Ceiling(vy1 - EdgeSlack));
                if (cr > cl && cb > ct)
                {
                    x0 = Math.Min(x0, cl);
                    y0 = Math.Min(y0, ct);
                    x1 = Math.Max(x1, cr);
                    y1 = Math.Max(y1, cb);
                }
                commands.Add(PluginValue.Map(
                    ("clip", Numbers(l, t, r, b)),
                    ("texture", PluginValue.From((long)texture(cmd.TextureId))),
                    ("first", PluginValue.From((long)cmd.IdxOffset)),
                    ("count", PluginValue.From((long)cmd.ElemCount)),
                    ("base", PluginValue.From((long)cmd.VtxOffset))));
            }
            if (commands.Count == 0)
            {
                continue;
            }
            if (x1 <= x0 || y1 <= y0)
            {
                continue;
            }

            int vertexAt = data.Count;
            int vertexLen = list.VtxBuffer.Size * VertexBytes;
            data.AddRange(new ReadOnlySpan<byte>((void*)list.VtxBuffer.Data, vertexLen).ToArray());
            int indexAt = data.Count;
            var wide = new byte[listIndices.Length * 4];
            for (int i = 0; i < listIndices.Length; i++)
            {
                BitConverter.TryWriteBytes(wide.AsSpan(i * 4), (uint)listIndices[i]);
            }
            data.AddRange(wide);

            uint id = WindowId(owner);
            while (!ids.Add(id))
            {
                id++;
            }
            bool pointer = !owner.StartsWith("##Tooltip", StringComparison.Ordinal)
                && !(clickThrough?.Contains(owner) ?? false);
            var window = new List<(string, PluginValue)>
            {
                ("id", PluginValue.From((long)id)),
                ("rect", Numbers(x0, y0, x1 - x0, y1 - y0)),
                ("captures", PluginValue.Map(
                    ("pointer", PluginValue.From(pointer)),
                    ("keyboard", PluginValue.From(pointer && state.WantKeyboard)),
                    ("text", PluginValue.From(pointer && state.WantText)))),
                ("cursor", PluginValue.From(state.Cursor)),
            };
            if (state.TextRect is { } tr && pointer && state.WantText)
            {
                window.Add(("text_rect", Numbers(tr[0], tr[1], tr[2], tr[3])));
            }
            window.Add(("lists", PluginValue.List(PluginValue.Map(
                ("vertices", Range(vertexAt, vertexLen)),
                ("indices", Range(indexAt, wide.Length)),
                ("commands", PluginValue.List(commands))))));
            windows.Add(PluginValue.Map(window.ToArray()));
        }
        return new EncodedFrame(PluginValue.Map(("windows", PluginValue.List(windows))), data.ToArray());
    }

    /// <summary>A window's number from its ImGui name: FNV-1a over its UTF-8 bytes.</summary>
    public static uint WindowId(string owner)
    {
        uint h = 2166136261;
        foreach (byte b in System.Text.Encoding.UTF8.GetBytes(owner))
        {
            h = (h ^ b) * 16777619;
        }
        return h;
    }

    private static PluginValue Range(int at, int len) =>
        PluginValue.Map(("at", PluginValue.From((long)at)), ("len", PluginValue.From((long)len)));

    private static PluginValue Numbers(params float[] values)
    {
        var items = new PluginValue[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            items[i] = PluginValue.From(Math.Round((double)values[i], 3));
        }
        return PluginValue.List(items);
    }

    /// <summary>The frame's name for ImGui's mouse cursor.</summary>
    public static string CursorName(ImGuiMouseCursor cursor) => cursor switch
    {
        ImGuiMouseCursor.None => "none",
        ImGuiMouseCursor.TextInput => "text",
        ImGuiMouseCursor.ResizeAll => "move",
        ImGuiMouseCursor.ResizeNS => "resize-ns",
        ImGuiMouseCursor.ResizeEW => "resize-ew",
        ImGuiMouseCursor.ResizeNESW => "resize-nesw",
        ImGuiMouseCursor.ResizeNWSE => "resize-nwse",
        ImGuiMouseCursor.Hand => "hand",
        _ => "arrow",
    };
}
