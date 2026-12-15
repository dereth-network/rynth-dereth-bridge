// Dear ImGui with no renderer: its frames sent to the host, the host's input fed back.

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ImGuiNET;
using RemotePlugin.Sdk;

namespace RemotePlugin.ImGui;

/// <summary>
/// One ImGui context driven by a host's windows of the plugin's own drawing (the
/// <c>ui.immediate</c> capability). The host tells the area (<c>ui.immediate.screen</c>), which
/// becomes ImGui's display size; its input (<c>ui.immediate.input</c>) goes into ImGui's IO; each
/// <see cref="Frame"/> runs ImGui and sends what it drew as <c>ui.immediate.frame</c>, only when it
/// changed. The font atlas is texture <see cref="FontTexture"/>; <see cref="AddTexture"/> uploads
/// others, under ids ImGui draws them by. ImGui's clipboard writes become <c>ui.immediate.copy</c>,
/// and its reads answer the last text the player pasted. ImGui keeps no settings file.
/// </summary>
/// <remarks>
/// Calls go out through the delegate given, in order: a mirror plugin passes its host's
/// <see cref="IMirrorHost.Call"/>. One bridge at a time per process: ImGui's clipboard and
/// input-method hooks are the process's own.
/// </remarks>
public sealed unsafe class ImGuiBridge : IDisposable
{
    /// <summary>The font atlas's texture id.</summary>
    public const uint FontTexture = 1;

    /// <summary>The most bytes one call carries: a larger texture is made empty and filled in bands.</summary>
    public const int CallBytesMax = 16 << 20;

    private static ImGuiBridge? _current;

    private readonly Action<string, PluginValue> _call;
    private readonly InputFeeder _input = new();
    private readonly List<string> _copied = new();
    private IntPtr _context;
    private IntPtr _clipboard;
    private uint _nextTexture = FontTexture + 1;
    private Vector2? _screen;
    private float[]? _imeRect;
    private EncodedFrame? _last;

    /// <summary>ImGui windows, by name, that let the pointer through (a click-through overlay).</summary>
    public ISet<string> ClickThrough { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The area the host draws in, once it has told it.</summary>
    public Vector2? Screen => _screen;

    /// <summary>The ImGui context, for code that draws into it from elsewhere (a plugin of the plugin).</summary>
    public IntPtr Context => _context;

    /// <summary>A new ImGui context, made current, its fonts' atlas uploaded.</summary>
    public ImGuiBridge(Action<string, PluginValue> call)
    {
        if (_current != null)
        {
            throw new InvalidOperationException("one ImGui bridge at a time");
        }
        _call = call ?? throw new ArgumentNullException(nameof(call));
        _context = ImGuiNET.ImGui.CreateContext();
        ImGuiNET.ImGui.SetCurrentContext(_context);
        _current = this;
        var io = ImGuiNET.ImGui.GetIO();
        io.NativePtr->IniFilename = null;
        io.BackendFlags |= ImGuiBackendFlags.HasMouseCursors;
        // Code drawing into this context (a plugin's) that leaves ImGui's stacks unbalanced, an exception
        // mid-window, is recovered from at the frame's end, not asserted on: an assert ends the process.
        io.ConfigErrorRecovery = true;
        io.ConfigErrorRecoveryEnableAssert = false;
        io.ConfigErrorRecoveryEnableTooltip = false;
        var platform = ImGuiNET.ImGui.GetPlatformIO();
        platform.Platform_SetClipboardTextFn = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, byte*, void>)&SetClipboard;
        platform.Platform_GetClipboardTextFn = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, byte*>)&GetClipboard;
        platform.Platform_SetImeDataFn = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, ImGuiPlatformImeData*, void>)&SetIme;
        UploadFonts();
    }

    /// <summary>Build the font atlas again (after adding fonts) and upload it.</summary>
    public void UploadFonts()
    {
        var fonts = ImGuiNET.ImGui.GetIO().Fonts;
        fonts.GetTexDataAsRGBA32(out IntPtr pixels, out int w, out int h, out int bpp);
        Upload(FontTexture, w, h, new ReadOnlySpan<byte>((void*)pixels, w * h * bpp));
        fonts.SetTexID((IntPtr)FontTexture);
    }

    /// <summary>Upload an RGBA picture; answers the id ImGui draws it by (<c>ImGui.Image</c>).</summary>
    public IntPtr AddTexture(ReadOnlySpan<byte> rgba, int width, int height)
    {
        uint id = _nextTexture++;
        Upload(id, width, height, rgba);
        return (IntPtr)id;
    }

    /// <summary>Replace part of a texture.</summary>
    public void UpdateTexture(IntPtr texture, int x, int y, int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (rgba.Length != width * height * 4)
        {
            throw new ArgumentException($"{width} by {height} is {width * height * 4} bytes, not {rgba.Length}");
        }
        int rows = Math.Max(1, CallBytesMax / (width * 4));
        for (int r = 0; r < height; r += rows)
        {
            int n = Math.Min(rows, height - r);
            _call("ui.immediate.texture", PluginValue.Map(
                ("id", PluginValue.From((long)(uint)texture)),
                ("width", PluginValue.From(0L)),
                ("height", PluginValue.From(0L)),
                ("region", PluginValue.List(PluginValue.From((long)x), PluginValue.From((long)(y + r)),
                    PluginValue.From((long)width), PluginValue.From((long)n))),
                ("pixels", PluginValue.FromBytes(rgba.Slice(r * width * 4, n * width * 4).ToArray()))));
        }
    }

    /// <summary>Free a texture.</summary>
    public void RemoveTexture(IntPtr texture) =>
        _call("ui.immediate.release", PluginValue.Map(("id", PluginValue.From((long)(uint)texture))));

    private void Upload(uint id, int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (rgba.Length != width * height * 4)
        {
            throw new ArgumentException($"{width} by {height} is {width * height * 4} bytes, not {rgba.Length}");
        }
        if (rgba.Length <= CallBytesMax)
        {
            _call("ui.immediate.texture", PluginValue.Map(
                ("id", PluginValue.From((long)id)),
                ("width", PluginValue.From((long)width)),
                ("height", PluginValue.From((long)height)),
                ("pixels", PluginValue.FromBytes(rgba.ToArray()))));
            return;
        }
        _call("ui.immediate.texture", PluginValue.Map(
            ("id", PluginValue.From((long)id)),
            ("width", PluginValue.From((long)width)),
            ("height", PluginValue.From((long)height))));
        UpdateTexture((IntPtr)id, 0, 0, width, height, rgba);
    }

    /// <summary>
    /// One event the host told the plugin: the area (<c>ui.immediate.screen</c>) or input on its
    /// windows (<c>ui.immediate.input</c>). Answers whether it was one of those.
    /// </summary>
    public bool Handle(string name, PluginValue data)
    {
        ImGuiNET.ImGui.SetCurrentContext(_context);
        switch (name)
        {
            case "ui.immediate.screen":
                _screen = new Vector2((float)data["width"].AsDouble(), (float)data["height"].AsDouble());
                return true;
            case InputFeeder.InputEvent:
                _input.Feed(ImGuiNET.ImGui.GetIO(), data);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Run one ImGui frame of <paramref name="seconds"/>, <paramref name="draw"/> drawing it, and send
    /// it when it changed. Nothing runs until the host has told the area.
    /// </summary>
    public bool Frame(double seconds, Action draw)
    {
        if (_screen is not { } screen)
        {
            return false;
        }
        ImGuiNET.ImGui.SetCurrentContext(_context);
        var io = ImGuiNET.ImGui.GetIO();
        io.DisplaySize = screen;
        io.DeltaTime = (float)Math.Max(seconds, 1e-4);
        // Fonts added since (by code drawing into this context): the atlas again, uploaded again.
        if (!io.Fonts.IsBuilt())
        {
            UploadFonts();
        }
        ImGuiNET.ImGui.NewFrame();
        if (_input.Blurred)
        {
            ImGuiNative.igSetWindowFocus_Str(null);
            _input.Blurred = false;
        }
        draw();
        ImGuiNET.ImGui.Render();
        var state = new EncodeState(
            io.WantCaptureKeyboard,
            io.WantTextInput,
            FrameEncoder.CursorName(ImGuiNET.ImGui.GetMouseCursor()),
            _imeRect);
        var frame = FrameEncoder.Encode(ImGuiNET.ImGui.GetDrawData(), state, t => (uint)t, ClickThrough);
        if (_last is null || !_last.Frame.Equals(frame.Frame) || !_last.Data.AsSpan().SequenceEqual(frame.Data))
        {
            _call("ui.immediate.frame", PluginValue.Map(
                ("frame", frame.Frame),
                ("data", PluginValue.FromBytes(frame.Data))));
            _last = frame;
        }
        foreach (var text in _copied)
        {
            _call("ui.immediate.copy", PluginValue.Map(("text", PluginValue.From(text))));
        }
        _copied.Clear();
        return true;
    }

    /// <summary>Text for the host's clipboard (<c>ui.immediate.copy</c>), sent after the next frame as ImGui's own
    /// copies are.</summary>
    public void Copy(string text) => _copied.Add(text);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void SetClipboard(IntPtr context, byte* text)
    {
        if (_current is { } b && text != null)
        {
            b._copied.Add(Marshal.PtrToStringUTF8((IntPtr)text) ?? "");
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static byte* GetClipboard(IntPtr context)
    {
        if (_current is not { } b)
        {
            return null;
        }
        if (b._clipboard != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(b._clipboard);
        }
        b._clipboard = Marshal.StringToCoTaskMemUTF8(b._input.Pasted);
        return (byte*)b._clipboard;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void SetIme(IntPtr context, IntPtr viewport, ImGuiPlatformImeData* data)
    {
        if (_current is { } b)
        {
            b._imeRect = data != null && data->WantVisible != 0
                ? new[] { data->InputPos.X, data->InputPos.Y, 1f, data->InputLineHeight }
                : null;
        }
    }

    public void Dispose()
    {
        if (_context != IntPtr.Zero)
        {
            ImGuiNET.ImGui.DestroyContext(_context);
            _context = IntPtr.Zero;
        }
        if (_clipboard != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(_clipboard);
            _clipboard = IntPtr.Zero;
        }
        if (_current == this)
        {
            _current = null;
        }
    }
}
