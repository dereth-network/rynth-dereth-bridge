// Rynth's panels (capability "ui") as a Dereth plugin's windows of its own drawing (ui.immediate).
//
// Rynth runs its plugins' ImGui itself and sends the draw lists; Dereth draws textured triangles
// through a scissor with the same 20-byte vertex and the same straight-alpha blend. So a frame
// crosses almost as it is: the indices widened to 32 bits, the texture ids made Dereth's (small
// numbers of the plugin's own), and, when the screen's scale isn't 1, the positions and clips taken
// from Rynth's pixels back to Dereth's logical pixels.
//
// The whole frame is one window covering the area. Dereth gives a window the pointer only where
// something of it is drawn (alpha at least 1/8), so the game still gets every click outside Rynth's
// windows, and one window keeps the focus steady while ImGui restacks its own windows. The keyboard
// and text follow ImGui's wants (UI_FRAME's flags).

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using RemotePlugin.Sdk;
using RynthLink;

namespace RynthLinkBridge;

public sealed class Panels
{
    /// <summary>The one window's number.</summary>
    public const long WindowId = 1;

    /// <summary>Dereth's largest texture side.</summary>
    public const int MaxTextureSide = 4096;

    private readonly Dictionary<ulong, long> _textures = new();
    private long _nextTexture = 2;   // Rynth's font atlas is 1 and stays 1

    /// <summary>The area Dereth gave, in its logical pixels, and its screen pixels to one of those.</summary>
    public float Width { get; private set; }
    public float Height { get; private set; }
    public float Scale { get; private set; } = 1f;

    /// <summary>Whether the player wants Rynth's panels shown (/rui toggles it).</summary>
    public bool Visible { get; set; } = true;

    /// <summary>Whether Dereth has told the area yet.</summary>
    public bool HasScreen => Width > 0 && Height > 0;

    /// <summary>ui.immediate.screen: the area changed. True when Rynth should be told.</summary>
    public bool Screen(PluginValue data)
    {
        float w = Num(data, "width"), h = Num(data, "height"), s = Num(data, "scale");
        if (!(s > 0)) s = 1f;
        bool changed = w != Width || h != Height || s != Scale;
        Width = w;
        Height = h;
        Scale = s;
        return changed;
    }

    /// <summary>UI_VIEW's numbers: Rynth draws in screen pixels, at the screen's scale.</summary>
    public (float Width, float Height, float Scale, bool Visible) View() => (Width * Scale, Height * Scale, Scale, Visible && HasScreen);

    /// <summary>Dereth's number for Rynth's texture, made on first sight.</summary>
    public long TextureFor(ulong rynthId)
    {
        if (rynthId == RemoteUiFont) return 1;
        if (_textures.TryGetValue(rynthId, out long id)) return id;
        id = _nextTexture++;
        _textures[rynthId] = id;
        return id;
    }

    /// <summary>Rynth's font atlas id.</summary>
    public const ulong RemoteUiFont = 1;

    /// <summary>Forgets Rynth's texture; answers Dereth's number for it, if it had one.</summary>
    public long? Released(ulong rynthId)
    {
        if (rynthId == RemoteUiFont) return 1;
        if (!_textures.Remove(rynthId, out long id)) return null;
        return id;
    }

    /// <summary>
    /// <c>ui.immediate.frame</c>'s arguments for Rynth's frame: one window over the area, its lists as
    /// Rynth drew them. An empty frame takes the window away.
    /// </summary>
    public PluginValue Frame(UiFrameData frame)
    {
        if (!Visible || frame.Lists.Count == 0)
        {
            return PluginValue.Map(("frame", PluginValue.Map(("windows", PluginValue.EmptyList))), ("data", Array.Empty<byte>()));
        }
        float inv = Scale > 0 && Scale != 1f ? 1f / Scale : 1f;
        int size = 0;
        foreach (UiDrawList l in frame.Lists) size += l.VertexCount * UiDrawList.VertexSize + l.IndexCount * 4;
        var data = new byte[size];
        int at = 0;
        var lists = new List<PluginValue>(frame.Lists.Count);
        foreach (UiDrawList l in frame.Lists)
        {
            int vertexAt = at;
            int vertexLen = l.VertexCount * UiDrawList.VertexSize;
            l.Vertices.Span.Slice(0, vertexLen).CopyTo(data.AsSpan(at));
            if (inv != 1f)
            {
                for (int v = 0; v < l.VertexCount; v++)
                {
                    Span<byte> p = data.AsSpan(at + v * UiDrawList.VertexSize);
                    BinaryPrimitives.WriteSingleLittleEndian(p, BinaryPrimitives.ReadSingleLittleEndian(p) * inv);
                    BinaryPrimitives.WriteSingleLittleEndian(p.Slice(4), BinaryPrimitives.ReadSingleLittleEndian(p.Slice(4)) * inv);
                }
            }
            at += vertexLen;
            int indexAt = at;
            ReadOnlySpan<byte> indices = l.Indices.Span;
            for (int i = 0; i < l.IndexCount; i++, at += 4)
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), BinaryPrimitives.ReadUInt16LittleEndian(indices.Slice(i * 2)));
            var commands = new List<PluginValue>(l.Commands.Length);
            foreach (UiCommand c in l.Commands)
            {
                if (c.ElemCount == 0 || c.ElemCount % 3 != 0 || c.IdxOffset + c.ElemCount > (uint)l.IndexCount) continue;
                float x0 = Math.Max(0, c.ClipX0 * inv), y0 = Math.Max(0, c.ClipY0 * inv);
                float x1 = Math.Min(Width, c.ClipX1 * inv), y1 = Math.Min(Height, c.ClipY1 * inv);
                if (x1 <= x0 || y1 <= y0) continue;
                commands.Add(PluginValue.Map(
                    ("clip", Numbers(x0, y0, x1, y1)),
                    ("texture", TextureFor(c.Texture)),
                    ("first", (long)c.IdxOffset),
                    ("count", (long)c.ElemCount),
                    ("base", (long)c.VtxOffset)));
            }
            if (commands.Count == 0) continue;
            lists.Add(PluginValue.Map(
                ("vertices", Range(vertexAt, vertexLen)),
                ("indices", Range(indexAt, l.IndexCount * 4)),
                ("commands", PluginValue.List(commands))));
        }
        if (lists.Count == 0)
        {
            return PluginValue.Map(("frame", PluginValue.Map(("windows", PluginValue.EmptyList))), ("data", Array.Empty<byte>()));
        }
        var window = PluginValue.Map(
            ("id", WindowId),
            ("rect", Numbers(0, 0, Width, Height)),
            ("captures", PluginValue.Map(
                ("pointer", true),
                ("keyboard", frame.WantKeyboard),
                ("text", frame.WantText))),
            ("cursor", frame.WantText ? "text" : "arrow"),
            ("lists", PluginValue.List(lists)));
        return PluginValue.Map(("frame", PluginValue.Map(("windows", PluginValue.List(window)))), ("data", data));
    }

    /// <summary>
    /// One <c>ui.immediate.input</c> event, given to Rynth's link (UI_INPUT): positions in Rynth's pixels,
    /// keys as Windows virtual-key codes. The pointer leaving goes as a position nowhere, as ImGui takes one.
    /// </summary>
    public void Input(LinkClient link, PluginValue e, ref Modifiers held)
    {
        float s = Scale > 0 ? Scale : 1f;
        float x = Num(e, "x") * s, y = Num(e, "y") * s;
        switch (e.GetString("kind"))
        {
            case "move":
                link.UiMouseMove(x, y);
                break;
            case "down":
            case "up":
                link.UiMouseMove(x, y);
                link.UiMouseButton(e.GetString("button") switch { "right" => 1, "middle" => 2, _ => 0 }, e.GetString("kind") == "down");
                break;
            case "wheel":
                link.UiMouseMove(x, y);
                link.UiWheel(0, Num(e, "wheel"));
                break;
            case "left":
                link.UiMouseMove(-float.MaxValue, -float.MaxValue);
                break;
            case "blur":
                link.UiFocusLost();
                held = default;
                break;
            case "key":
                SetModifier(link, ref held.Ctrl, Flag(e, "ctrl"), 0x11);
                SetModifier(link, ref held.Shift, Flag(e, "shift"), 0x10);
                SetModifier(link, ref held.Alt, Flag(e, "alt"), 0x12);
                if (e.GetString("key") is { } name && VirtualKey(name) is int vk && vk is not (0x10 or 0x11 or 0x12))
                    link.UiKey(vk, Flag(e, "down"));
                break;
            case "text":
            case "paste":
                if (e.GetString("text") is { } text)
                {
                    for (int i = 0; i < text.Length; i++)
                    {
                        int cp = char.ConvertToUtf32(text, i);
                        if (char.IsHighSurrogate(text[i])) i++;
                        if (cp >= 0x20) link.UiChar((uint)cp);
                    }
                }
                break;
        }
    }

    /// <summary>The modifiers Rynth was last told are down.</summary>
    public struct Modifiers
    {
        public bool Ctrl, Shift, Alt;
    }

    private static void SetModifier(LinkClient link, ref bool was, bool now, int vk)
    {
        if (was == now) return;
        was = now;
        link.UiKey(vk, now);
    }

    /// <summary>Dereth's name of a key as a Windows virtual-key code.</summary>
    public static int? VirtualKey(string name)
    {
        if (name.Length == 1 && name[0] is >= 'a' and <= 'z') return 0x41 + (name[0] - 'a');
        if (name.Length == 1 && name[0] is >= '0' and <= '9') return 0x30 + (name[0] - '0');
        if (name.StartsWith("keypad_", StringComparison.Ordinal) && name.Length == 8 && name[7] is >= '0' and <= '9') return 0x60 + (name[7] - '0');
        if (name.Length >= 2 && name[0] == 'f' && int.TryParse(name.AsSpan(1), out int f) && f is >= 1 and <= 24) return 0x70 + f - 1;
        return name switch
        {
            "backspace" => 0x08,
            "tab" => 0x09,
            "enter" => 0x0D,
            "escape" => 0x1B,
            "space" => 0x20,
            "page_up" => 0x21,
            "page_down" => 0x22,
            "end" => 0x23,
            "home" => 0x24,
            "left" => 0x25,
            "up" => 0x26,
            "right" => 0x27,
            "down" => 0x28,
            "insert" => 0x2D,
            "delete" => 0x2E,
            "shift" => 0x10,
            "ctrl" => 0x11,
            "alt" => 0x12,
            _ => null,
        };
    }

    private static bool Flag(PluginValue e, string key) => e[key].Kind == ValueKind.Bool && e[key].AsBool();

    private static float Num(PluginValue e, string key) => e[key].Kind is ValueKind.Integer or ValueKind.Number ? (float)e[key].AsDouble() : 0f;

    private static PluginValue Range(int at, int len) => PluginValue.Map(("at", (long)at), ("len", (long)len));

    private static PluginValue Numbers(params float[] values)
    {
        var items = new PluginValue[values.Length];
        for (int i = 0; i < values.Length; i++) items[i] = Math.Round((double)values[i], 3);
        return PluginValue.List(items);
    }
}
