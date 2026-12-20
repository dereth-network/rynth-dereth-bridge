// The table's shortcut and key entries from the plugin contract's toolbar and bindings: each entry's mapping, with a
// host the test plays (what it was asked, and its answers when the test gives them).

using RemotePlugin.Sdk;
using RynthCore.Headless.Host;
using Xunit;

namespace RynthSidecar.Tests;

public unsafe class ShortcutsAndKeysTests
{
    private sealed class FakeHost
    {
        public readonly List<(string Op, PluginValue Args, Action<CallResult> Then)> Calls = new();
        public readonly List<(string Action, PluginValue Args, Action<bool, string, PluginValue> Done)> Acts = new();
        public readonly List<(string Op, PluginValue Args)> Now = new();
        public Func<string, PluginValue, CallResult?> AnswerNow = (_, _) => null;
        public bool Gesture = true;
        public long Ms = 1000;

        public ShortcutsAndKeys Keys()
        {
            var k = new ShortcutsAndKeys((op, args, then) => Calls.Add((op, args, then)), (a, args, done) => Acts.Add((a, args, done)),
                (op, args, _) => { Now.Add((op, args)); return AnswerNow(op, args); }, () => Gesture, () => Ms);
            return k;
        }
    }

    private static PluginValue Slot(long n, string kind, long id) =>
        PluginValue.Map(("slot", PluginValue.From(n)), ("kind", PluginValue.From(kind)), (kind == "spell" ? "spell" : "item", PluginValue.From(id)));

    [Fact]
    public void The_shortcut_slots_are_the_toolbars_slots_once_it_has_come()
    {
        var host = new FakeHost();
        ShortcutsAndKeys keys = host.Keys();
        var objects = new uint[18];
        var spells = new uint[18];
        Assert.Equal(0, keys.ReadShortcuts(objects, spells));
        keys.OnFrame(inWorld: true);
        Assert.Contains(host.Calls, c => c.Op == "events.subscribe" && c.Args.GetString("event") == "toolbar.changed");
        var get = host.Calls.Single(c => c.Op == "toolbar.get");
        get.Then(CallResult.Ok(PluginValue.Map(("slots", PluginValue.List(Slot(1, "item", 0x80000123), Slot(5, "spell", 6))))));
        Assert.Equal(18, keys.ReadShortcuts(objects, spells));
        Assert.Equal(0x80000123u, objects[0]);
        Assert.Equal(6u, spells[4]);
        Assert.Equal(0u, objects[4]);

        // A change: slot 1 emptied, slot 18 filled.
        keys.OnEvent(new HostEvent("toolbar.changed", PluginValue.Map(("slots", PluginValue.List(Slot(18, "item", 0x80000200))))));
        keys.ReadShortcuts(objects, spells);
        Assert.Equal(0u, objects[0]);
        Assert.Equal(0x80000200u, objects[17]);
    }

    [Fact]
    public void A_slot_is_used_at_once_and_filled_or_emptied_only_after_a_gesture()
    {
        var host = new FakeHost { Gesture = false };
        ShortcutsAndKeys keys = host.Keys();
        Assert.Equal(1, keys.Shortcut(0, 2, 0));
        Assert.Equal(("character.use_shortcut", 3L), (host.Acts[^1].Action, host.Acts[^1].Args["slot"].AsInt64()));
        Assert.Equal(0, keys.Shortcut(1, 2, 0x80000123));
        Assert.Equal(0, keys.Shortcut(2, 2, 0));
        Assert.Single(host.Acts);

        host.Gesture = true;
        Assert.Equal(1, keys.Shortcut(1, 2, 0x80000123));
        Assert.Equal("character.set_shortcut", host.Acts[^1].Action);
        Assert.Equal(3L, host.Acts[^1].Args["slot"].AsInt64());
        Assert.Equal(0x80000123L, host.Acts[^1].Args["id"].AsInt64());
        Assert.Equal(1, keys.Shortcut(2, 17, 0));
        Assert.Equal(18L, host.Acts[^1].Args["slot"].AsInt64());
        Assert.False(host.Acts[^1].Args.TryGet("id", out _));
        Assert.Equal(0, keys.Shortcut(0, 18, 0));
    }

    [Fact]
    public void An_actions_keys_are_the_hosts_names_for_them_and_a_command_is_its_line()
    {
        var host = new FakeHost();
        ShortcutsAndKeys keys = host.Keys();
        Assert.Equal("", keys.ActionKeys("UseQuickSlot_5"));
        var of = host.Calls.Single(c => c.Op == "bindings.of");
        Assert.Equal("UseQuickSlot_5", of.Args["target"].AsString());
        of.Then(CallResult.Ok(PluginValue.List(PluginValue.From("F5"), PluginValue.From("Ctrl+5"))));
        Assert.Equal("F5, Ctrl+5", keys.ActionKeys("UseQuickSlot_5"));

        keys.ActionKeys("/rdef use 2");
        Assert.Equal("rdef use 2", host.Calls[^1].Args["target"].GetString("command"));

        // Read again within the time it stays fresh: no second ask; after it, asked again.
        int asked = host.Calls.Count;
        keys.ActionKeys("UseQuickSlot_5");
        Assert.Equal(asked, host.Calls.Count);
        host.Ms += ShortcutsAndKeys.KeysFreshMs;
        keys.ActionKeys("UseQuickSlot_5");
        Assert.Equal(asked + 1, host.Calls.Count);
    }

    [Fact]
    public void A_key_capture_waits_for_the_hosts_prompt_and_answers_the_key_the_player_pressed()
    {
        var host = new FakeHost();
        ShortcutsAndKeys keys = host.Keys();
        Assert.Equal(1, keys.CaptureKey(0, out _));
        Assert.Equal("bindings.capture", host.Acts[^1].Action);
        Assert.Equal(0, keys.CaptureKey(1, out _));
        host.Acts[^1].Done(true, "", PluginValue.Map(("key", PluginValue.From("F6")), ("token", PluginValue.From(7L))));
        Assert.Equal(1, keys.CaptureKey(1, out string text));
        Assert.Equal("F6", text);

        // Cancelled in the prompt: nil.
        keys.CaptureKey(0, out _);
        host.Acts[^1].Done(true, "", PluginValue.Null);
        Assert.Equal(2, keys.CaptureKey(1, out _));

        // No gesture: no prompt, and the capture is cancelled.
        host.Gesture = false;
        int acts = host.Acts.Count;
        keys.CaptureKey(0, out _);
        Assert.Equal(acts, host.Acts.Count);
        Assert.Equal(2, keys.CaptureKey(1, out _));
    }

    private static ShortcutsAndKeys Captured(FakeHost host, string key, long token)
    {
        ShortcutsAndKeys keys = host.Keys();
        keys.CaptureKey(0, out _);
        host.Acts[^1].Done(true, "", PluginValue.Map(("key", PluginValue.From(key)), ("token", PluginValue.From(token))));
        return keys;
    }

    [Fact]
    public void A_check_reads_the_hosts_answer_for_the_captured_key()
    {
        var host = new FakeHost();
        ShortcutsAndKeys keys = Captured(host, "F6", 7);
        PluginValue answer = PluginValue.Map(("state", PluginValue.From("taken")), ("from", PluginValue.List(PluginValue.From("UseQuickSlot_2"))));
        host.AnswerNow = (_, _) => CallResult.Ok(answer);
        Assert.Equal(1, keys.SetKey("UseQuickSlot_5", "F6", 0, out string message));
        Assert.Equal("bindings.check", host.Now[^1].Op);
        Assert.Equal(7L, host.Now[^1].Args["token"].AsInt64());
        Assert.Contains("UseQuickSlot_2", message);

        answer = PluginValue.Map(("state", PluginValue.From("free")));
        Assert.Equal(0, keys.SetKey("UseQuickSlot_5", "F6", 0, out _));
        answer = PluginValue.Map(("state", PluginValue.From("refused")), ("from", PluginValue.List(PluginValue.From("Escape"))));
        Assert.Equal(-1, keys.SetKey("UseQuickSlot_5", "F6", 0, out _));
        // A key that wasn't pressed in the prompt has no token: a plugin can't name one.
        Assert.Equal(-1, keys.SetKey("UseQuickSlot_5", "F7", 0, out _));
    }

    [Fact]
    public void A_bind_gives_the_target_the_captured_key_and_an_unbind_takes_a_named_one_off_both_after_a_gesture()
    {
        var host = new FakeHost();
        ShortcutsAndKeys keys = Captured(host, "F6", 7);
        Assert.Equal(1, keys.SetKey("UseQuickSlot_5", "F6", 1, out _));
        Assert.Equal("bindings.bind", host.Acts[^1].Action);
        Assert.Equal("UseQuickSlot_5", host.Acts[^1].Args["target"].AsString());
        Assert.Equal(7L, host.Acts[^1].Args["token"].AsInt64());

        Assert.Equal(1, keys.SetKey("/rdef use 2", "F6", 3, out _));
        Assert.Equal("rdef use 2", host.Acts[^1].Args["target"].GetString("command"));

        Assert.Equal(1, keys.SetKey("UseQuickSlot_5", "Ctrl+5", 2, out _));
        Assert.Equal("bindings.unbind", host.Acts[^1].Action);
        Assert.Equal("Ctrl+5", host.Acts[^1].Args["key"].AsString());

        host.Gesture = false;
        int acts = host.Acts.Count;
        Assert.Equal(-1, keys.SetKey("UseQuickSlot_5", "F6", 1, out _));
        Assert.Equal(-1, keys.SetKey("UseQuickSlot_5", "Ctrl+5", 2, out _));
        Assert.Equal(acts, host.Acts.Count);
    }

    [Fact]
    public void The_five_entries_are_in_the_table_the_plugins_load_with()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        var host = new FakeHost();
        ShortcutsAndKeys keys = host.Keys();
        var plugins = BridgeTable.Host(ctx, fx.Fed, out _, fill: keys.Fill);
        string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), Path.Combine(dir, "fakeai.dll"));
        Assert.True(plugins.Load(Path.Combine(dir, "fakeai.dll")));
        RynthCore.PluginSdk.RynthCoreApiNative* table = BridgeTable.Of(plugins);
        Assert.All(new[] { table->GetShortcutsFn, table->ShortcutActionFn, table->GetActionKeysFn, table->KeyCaptureFn, table->SetActionKeyFn },
            p => Assert.NotEqual(IntPtr.Zero, p));
        keys.Toolbar(PluginValue.Map(("slots", PluginValue.List(Slot(3, "item", 0x80000777)))));
        uint* objects = stackalloc uint[18];
        uint* spells = stackalloc uint[18];
        Assert.Equal(18, ((delegate* unmanaged[Cdecl]<uint*, uint*, int, int>)table->GetShortcutsFn)(objects, spells, 18));
        Assert.Equal(0x80000777u, objects[2]);
    }
}
