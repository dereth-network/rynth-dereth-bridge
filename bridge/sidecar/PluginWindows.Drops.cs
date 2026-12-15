// ============================================================================
//  rynth-sidecar - PluginWindows.Drops.cs
//  The plugin API's DropTarget (v90) for the windows the plugins draw here: each frame a plugin's window
//  publishes a rect that takes items (in ImGui's screen coordinates, accepting or not); a game object the
//  player lets go of over one (the host's ui.dropped, over these windows) is that window's, handed to the
//  plugin at its next call and never to the faces under it. *dragging says whether the player carries an
//  object on the pointer (the frame fact drag).
// ============================================================================

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RemotePlugin.Sdk;

namespace RynthSidecar;

public sealed partial class PluginWindows
{
    /// <summary>The object the player carries on the pointer (0: none), as the host's frame facts say.</summary>
    public Func<uint>? Carried { get; set; }

    private readonly Dictionary<string, (Vector4 Rect, bool Accepting)> _dropTargets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Vector4 Rect, bool Accepting)> _drawnTargets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, uint> _drops = new(StringComparer.Ordinal);

    /// <summary>The API table's DropTargetFn.</summary>
    public unsafe IntPtr DropSlot => (IntPtr)(delegate* unmanaged[Cdecl]<byte*, float, float, float, float, int, int*, uint>)&DropTarget;

    /// <summary>The rects the plugins published in the frame drawn last, by window: what a drop now lands on.</summary>
    public IReadOnlyDictionary<string, (Vector4 Rect, bool Accepting)> DropTargets => _drawnTargets;

    /// <summary>Before a frame's drawing: the rects the last one published are the ones drops land on until it ends.</summary>
    private void TurnDropTargets()
    {
        _drawnTargets.Clear();
        foreach (var (k, v) in _dropTargets) _drawnTargets[k] = v;
        _dropTargets.Clear();
    }

    /// <summary>A ui.dropped over these windows: true when a plugin window's accepting rect takes it.</summary>
    private bool DropOnPluginTarget(uint obj, float x, float y)
    {
        foreach (var (window, (rect, accepting)) in _drawnTargets)
        {
            if (!accepting || x < rect.X || x > rect.Z || y < rect.Y || y > rect.W) continue;
            _drops[window] = obj;
            Log?.Invoke($"[windows] 0x{obj:X8} dropped on {window}");
            return true;
        }
        return false;
    }

    /// <summary>
    /// v90: publishes <paramref name="window"/>'s rect for this frame (flags 1 = accepting) and answers the object
    /// dropped on it since the last call (0: none); *dragging = 1 while the player carries an object.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe uint DropTarget(byte* window, float x0, float y0, float x1, float y1, int flags, int* dragging)
    {
        try
        {
            if (_live is not { } w) return 0;
            if (dragging != null) *dragging = (w.Carried?.Invoke() ?? 0) != 0 ? 1 : 0;
            if (ReadKey(window) is not string title) return 0;
            w._dropTargets[title] = (new Vector4(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1)), (flags & 1) != 0);
            return w._drops.Remove(title, out uint obj) ? obj : 0;
        }
        catch { return 0; }
    }
}
