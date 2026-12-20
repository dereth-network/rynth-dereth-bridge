// ============================================================================
//  rynth-sidecar - ShortcutsAndKeys.cs
//  The API table's five shortcut and key entries (v90), from the plugin contract's `toolbar` and `bindings`:
//
//    GetShortcuts       toolbar.get / toolbar.changed: slot n of 18, its object or spell
//    ShortcutAction     0 use: character.use_shortcut(n + 1); 1 put: character.set_shortcut(n + 1, id); 2 empty:
//                       character.set_shortcut(n + 1) (both only after a gesture)
//    GetActionKeys      bindings.of(action), the names joined with ", "; "/cmd" is { command = "cmd" }
//    KeyCapture         0 start: bindings.capture() (only after a gesture); 1 poll: pending 0, a key 1 (its name in
//                       the buffer, its token kept by that name), cancelled 2; 2 stop: nothing to do (the player's
//                       Esc or the prompt's Cancel ends the host's prompt), the capture counts as cancelled here
//    SetActionKey       0 check: bindings.check(action, token): free 0, taken 1 (what has it, in the message), refused
//                       -1, unchanged 0; 1 bind: bindings.bind(action, token); 2 unbind: bindings.unbind(action, key);
//                       3 a command's key: bindings.bind({ command }, token) (binds, unbinds and captures only
//                       after a gesture)
//
//  A plugin never names a key: it holds the token for one the player pressed in the host's prompt, kept here by the
//  key's name, which is all the engine's entries carry. RynthCore answers these at once; the contract answers later,
//  so the toolbar and each action's keys are kept from the last answer (asked again every couple of seconds while a
//  plugin reads them, and at once after a bind), and an action is queued and answered "queued" as the engine does.
//  A check waits for the host's answer, briefly, on the frame thread: the plugins check a key as they draw, just
//  after the player pressed it.
//
//  A gesture is a press, a key or text on the sidecar's windows, or a typed command, within 30 s (HostContract).
// ============================================================================

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using RemotePlugin.Sdk;
using RynthCore.Headless.Host;

using RynthCore.PluginSdk;

namespace RynthSidecar;

public sealed class ShortcutsAndKeys
{
    /// <summary>The slots of the game's shortcut bar.</summary>
    public const int Slots = 18;

    /// <summary>How old an action's keys may be before a read asks the host again.</summary>
    public const long KeysFreshMs = 2000;

    /// <summary>How long a check waits for the host's answer.</summary>
    public const int CheckWaitMs = 2000;

    private readonly Action<string, PluginValue, Action<CallResult>> _call;
    private readonly Action<string, PluginValue, Action<bool, string, PluginValue>> _act;
    private readonly Func<string, PluginValue, int, CallResult?> _callNow;
    private readonly Func<bool> _activated;
    private readonly Func<long> _nowMs;
    private readonly object _sync = new();

    private readonly uint[] _objects = new uint[Slots], _spells = new uint[Slots];
    private bool _toolbarKnown, _askingToolbar, _started;
    private long _nextToolbarAsk;

    private sealed class Keys
    {
        public string Text = "";
        public long AskedAt = long.MinValue / 2;
        public bool Asking, Known;
    }
    private readonly Dictionary<string, Keys> _keys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _tokens = new(StringComparer.OrdinalIgnoreCase);

    private enum Capture { None, Waiting, Pressed, Cancelled }
    private Capture _capture;
    private string _captured = "";

    /// <summary>Lines worth a note (a refused action, a capture the host turned down).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>What a bind or an unbind came to, for the player, as the engine says it in chat.</summary>
    public Action<string, bool>? Tell { get; set; }

    /// <param name="call">A call of the contract; its answer handed back on the frame thread.</param>
    /// <param name="act">An action (act.request); told on the frame thread how it ended and with what value.</param>
    /// <param name="callNow">A call answered on this thread within the time given, or null when it wasn't.</param>
    /// <param name="activated">Whether the player made a gesture on the sidecar's windows lately.</param>
    public ShortcutsAndKeys(Action<string, PluginValue, Action<CallResult>> call, Action<string, PluginValue, Action<bool, string, PluginValue>> act,
        Func<string, PluginValue, int, CallResult?> callNow, Func<bool> activated, Func<long> nowMs)
    {
        _call = call;
        _act = act;
        _callNow = callNow;
        _activated = activated;
        _nowMs = nowMs;
    }

    /// <summary>Over the mirror link: its calls, its own actions, and a call waited for on the frame thread.</summary>
    public static ShortcutsAndKeys Over(MirrorLink link, Func<bool> activated, Func<long> nowMs) =>
        new(link.CallThen, link.ActValueThen, (op, args, ms) =>
        {
            Task<CallResult>? t = link.Host?.Call(op, args);
            return t != null && t.Wait(ms) && t.IsCompletedSuccessfully ? t.Result : null;
        }, activated, nowMs);

    // ── the frame ──────────────────────────────────────────────────────────

    /// <summary>Each frame of the link: listens for the toolbar once, and asks for it until it is known.</summary>
    public void OnFrame(bool inWorld)
    {
        if (!_started)
        {
            _started = true;
            _call("events.subscribe", PluginValue.Map(("event", "toolbar.changed")), _ => { });
        }
        long now = _nowMs();
        if (inWorld && !_toolbarKnown && !_askingToolbar && now >= _nextToolbarAsk)
        {
            _askingToolbar = true;
            _nextToolbarAsk = now + 2000;
            _call("toolbar.get", PluginValue.EmptyMap, res =>
            {
                _askingToolbar = false;
                if (res.IsOk) Toolbar(res.Value);
            });
        }
    }

    /// <summary>One of the host's events: the toolbar's change is this one's.</summary>
    public void OnEvent(HostEvent e)
    {
        if (e.Name == "toolbar.changed") Toolbar(e.Data);
    }

    /// <summary>The bar as toolbar.get or toolbar.changed gives it ({ slots }); nil, before the world, leaves it unknown.</summary>
    public void Toolbar(PluginValue bar)
    {
        if (bar.Kind != ValueKind.Map || bar["slots"].Kind != ValueKind.List) return;
        lock (_sync)
        {
            Array.Clear(_objects);
            Array.Clear(_spells);
            foreach (PluginValue s in bar["slots"].AsList())
            {
                if (s["slot"].Kind != ValueKind.Integer) continue;
                long n = s["slot"].AsInt64();
                if (n is < 1 or > Slots) continue;
                if (s["item"].Kind == ValueKind.Integer) _objects[n - 1] = s["item"].AsUInt32();
                if (s["spell"].Kind == ValueKind.Integer) _spells[n - 1] = s["spell"].AsUInt32();
            }
            _toolbarKnown = true;
        }
    }

    // ── the entries, as the engine answers them ─────────────────────────────

    /// <summary>GetShortcuts: the 18 slots' objects and spells; 18, or 0 while the bar isn't known.</summary>
    public int ReadShortcuts(Span<uint> objects, Span<uint> spells)
    {
        lock (_sync)
        {
            if (!_toolbarKnown) return 0;
            for (int i = 0; i < Slots; i++)
            {
                if (i < objects.Length) objects[i] = _objects[i];
                if (i < spells.Length) spells[i] = _spells[i];
            }
            return Slots;
        }
    }

    /// <summary>ShortcutAction: 1 queued, 0 refused (a slot out of range, a put or an empty with no gesture behind it).</summary>
    public int Shortcut(int op, int slot, uint objectId)
    {
        if (slot is < 0 or >= Slots) return 0;
        PluginValue n = PluginValue.From((long)slot + 1);
        switch (op)
        {
            case 0:
                _act("character.use_shortcut", PluginValue.Map(("slot", n)), Ended("character.use_shortcut"));
                return 1;
            case 1 when objectId != 0 && _activated():
                _act("character.set_shortcut", PluginValue.Map(("slot", n), ("id", PluginValue.From((long)objectId))), Ended("character.set_shortcut"));
                return 1;
            case 2 when _activated():
                _act("character.set_shortcut", PluginValue.Map(("slot", n)), Ended("character.set_shortcut"));
                return 1;
            default:
                return 0;
        }
    }

    private Action<bool, string, PluginValue> Ended(string action) => (ok, why, _) =>
    {
        if (!ok) Log?.Invoke($"[keys] {action}: {why}");
    };

    /// <summary>The contract's target for an engine action: a key-map action by name, or "/cmd" as { command = "cmd" }.</summary>
    public static PluginValue Target(string action) =>
        action.StartsWith('/') ? PluginValue.Map(("command", PluginValue.From(action[1..]))) : PluginValue.From(action);

    /// <summary>GetActionKeys: the keys on <paramref name="action"/> as the host names them, ", " between; "" while unknown.</summary>
    public string ActionKeys(string action)
    {
        Keys k;
        lock (_sync)
        {
            if (!_keys.TryGetValue(action, out k!)) _keys[action] = k = new Keys();
            if (k.Asking || _nowMs() - k.AskedAt < KeysFreshMs) return k.Text;
            k.Asking = true;
            k.AskedAt = _nowMs();
        }
        _call("bindings.of", PluginValue.Map(("target", Target(action))), res =>
        {
            lock (_sync)
            {
                k.Asking = false;
                k.Known = true;
                k.Text = res.IsOk && res.Value.Kind == ValueKind.List
                    ? string.Join(", ", res.Value.AsList().Select(v => v.Kind == ValueKind.String ? v.AsString() : "").Where(s => s.Length > 0))
                    : "";
            }
        });
        return k.Text;
    }

    /// <summary>Every action's keys asked again at the next read (a bind or an unbind changed them).</summary>
    private void KeysChanged()
    {
        lock (_sync)
            foreach (Keys k in _keys.Values) k.AskedAt = long.MinValue / 2;
    }

    /// <summary>KeyCapture: 0 start, 1 poll (0 waiting, 1 a key, its name in <paramref name="text"/>, 2 cancelled), 2 stop.</summary>
    public int CaptureKey(int op, out string text)
    {
        text = "";
        switch (op)
        {
            case 0:
                if (!_activated())
                {
                    _capture = Capture.Cancelled;
                    return 0;
                }
                _capture = Capture.Waiting;
                _act("bindings.capture", PluginValue.EmptyMap, (ok, why, value) =>
                {
                    if (_capture != Capture.Waiting) return;
                    if (ok && value.Kind == ValueKind.Map && value.GetString("key") is { Length: > 0 } key && value["token"].Kind == ValueKind.Integer)
                    {
                        lock (_sync) _tokens[key] = value["token"].AsInt64();
                        _captured = key;
                        _capture = Capture.Pressed;
                        return;
                    }
                    if (!ok) Log?.Invoke($"[keys] bindings.capture: {why}");
                    _capture = Capture.Cancelled;
                });
                return 1;
            case 1:
                switch (_capture)
                {
                    case Capture.Waiting: return 0;
                    case Capture.Pressed:
                        text = _captured;
                        return 1;
                    default: return 2;
                }
            case 2:
                if (_capture == Capture.Waiting) _capture = Capture.Cancelled;
                return 1;
            default:
                return -1;
        }
    }

    /// <summary>SetActionKey: 0 check, 1 bind, 2 unbind, 3 a command's key; what it came to in <paramref name="message"/>.</summary>
    public int SetKey(string action, string key, int op, out string message)
    {
        message = "";
        if (action.Length == 0 || key.Length == 0) { message = "No action or key."; return -1; }
        PluginValue target = Target(action);
        long token = 0;
        bool held;
        lock (_sync) held = _tokens.TryGetValue(key, out token);
        if (op is 0 or 1 or 3 && !held)
        {
            message = $"Press {key} in the prompt for a key first: a plugin can't name a key here, only take the one the player pressed.";
            return -1;
        }
        if (op is 3 && !action.StartsWith('/')) { message = "Not a command (\"/rdef use 3\")."; return -1; }
        switch (op)
        {
            case 0:
            {
                CallResult? r = _callNow("bindings.check", PluginValue.Map(("target", target), ("token", PluginValue.From(token))), CheckWaitMs);
                if (r is not { IsOk: true } res || res.Value.Kind != ValueKind.Map)
                {
                    message = r is { IsOk: false } bad ? bad.ErrorText ?? "The host can't check that key." : "The host didn't answer in time.";
                    return -1;
                }
                string from = From(res.Value["from"]);
                Log?.Invoke($"[keys] check {action} {key}: {res.Value.GetString("state")}{(from.Length > 0 ? " from " + from : "")}");
                switch (res.Value.GetString("state"))
                {
                    case "free": return 0;
                    case "unchanged": message = $"{key} is on it already."; return 0;
                    case "taken": message = $"{key} is on {from}."; return 1;
                    default: message = $"{key} is the game's own for {from}, which keeps it."; return -1;
                }
            }
            case 1 or 3:
                if (!_activated()) { message = "Click the window first: a key is given only with the player's click."; return -1; }
                _act("bindings.bind", PluginValue.Map(("target", target), ("token", PluginValue.From(token))), (ok, why, value) =>
                {
                    KeysChanged();
                    string off = From(value);
                    Log?.Invoke($"[keys] bind {action} {key}: {(ok ? "done" : why)}{(off.Length > 0 ? ", off " + off : "")}");
                    Tell?.Invoke(ok ? $"{key} is on {action}{(off.Length > 0 ? $" (it came off {off})" : "")}." : $"{key} wasn't given to {action}: {why}", ok);
                });
                return 1;
            case 2:
                if (!_activated()) { message = "Click the window first: a key is taken off only with the player's click."; return -1; }
                _act("bindings.unbind", PluginValue.Map(("target", target), ("key", PluginValue.From(key))), (ok, why, _) =>
                {
                    KeysChanged();
                    Tell?.Invoke(ok ? $"{key} is off {action}." : $"{key} wasn't taken off {action}: {why}", ok);
                });
                return 1;
            default:
                message = "Unknown op.";
                return -1;
        }
    }

    /// <summary>What a check or a bind names as having the key: actions by name, a plugin's command as "/cmd".</summary>
    private static string From(PluginValue from) => from.Kind != ValueKind.List ? "" : string.Join(", ", from.AsList().Select(f =>
        f.Kind == ValueKind.String ? f.AsString() : f.Kind == ValueKind.Map && f.GetString("command") is string c ? "/" + c : "").Where(s => s.Length > 0));

    // ── the table's entries ─────────────────────────────────────────────────

    private static ShortcutsAndKeys? _live;

    /// <summary>Before the plugins load: this answers the table's five entries (one sidecar has one bar and one set of keys).</summary>
    public unsafe void Fill(BridgeTable table)
    {
        _live = this;
        RynthCoreApiNative* api = table.Api;
        api->GetShortcutsFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint*, uint*, int, int>)&GetShortcutsSlot;
        api->ShortcutActionFn = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, uint, int>)&ShortcutActionSlot;
        api->GetActionKeysFn = (IntPtr)(delegate* unmanaged[Cdecl]<byte*, byte*, int, int>)&GetActionKeysSlot;
        api->KeyCaptureFn = (IntPtr)(delegate* unmanaged[Cdecl]<int, byte*, int, int>)&KeyCaptureSlot;
        api->SetActionKeyFn = (IntPtr)(delegate* unmanaged[Cdecl]<byte*, byte*, int, byte*, int, int>)&SetActionKeySlot;
    }

    private static unsafe string Utf8(byte* s, int max)
    {
        if (s == null) return "";
        int n = 0;
        while (n < max && s[n] != 0) n++;
        return Encoding.UTF8.GetString(s, n);
    }

    /// <summary>The text into the caller's buffer, ended with a nul, cut to fit; its whole length in bytes.</summary>
    private static unsafe int Put(string text, byte* buffer, int length)
    {
        byte[] b = Encoding.UTF8.GetBytes(text);
        if (buffer != null && length > 0)
        {
            int n = Math.Min(b.Length, length - 1);
            for (int i = 0; i < n; i++) buffer[i] = b[i];
            buffer[n] = 0;
        }
        return b.Length;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe int GetShortcutsSlot(uint* objects, uint* spells, int max)
    {
        try
        {
            if (_live == null || objects == null || spells == null || max <= 0) return 0;
            return _live.ReadShortcuts(new Span<uint>(objects, max), new Span<uint>(spells, max));
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int ShortcutActionSlot(int op, int slot, uint objectId)
    {
        try { return _live?.Shortcut(op, slot, objectId) ?? 0; }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe int GetActionKeysSlot(byte* action, byte* buffer, int length)
    {
        try
        {
            string a = Utf8(action, 260);
            if (_live == null || a.Length == 0 || a.Length > 64) return -1;
            return Put(_live.ActionKeys(a), buffer, length);
        }
        catch { return -1; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe int KeyCaptureSlot(int op, byte* buffer, int length)
    {
        try
        {
            if (_live == null) return 2;
            int r = _live.CaptureKey(op, out string text);
            if (op == 1) Put(text, buffer, length);
            return r;
        }
        catch { return 2; }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe int SetActionKeySlot(byte* action, byte* key, int op, byte* message, int length)
    {
        try
        {
            if (_live == null) { Put("This host has no keys.", message, length); return -1; }
            int r = _live.SetKey(Utf8(action, 260), Utf8(key, 164), op, out string text);
            Put(text, message, length);
            return r;
        }
        catch { return -1; }
    }
}
