// The client's own lines for the sidecar's casts, kept from the plugins: the host casts as the spell bar does and
// prints the spell bar's "Casting X" and its refusals before anything is sent, naming the action that caused them;
// the engine Rynth's plugins know casts for a plugin without those, and RynthAi takes "Casting X" for the player
// casting by hand. Through the stand-in RynthAi (bridge/tests/fakeai), which logs each chat line it hears.

using RemotePlugin.Sdk;
using RynthCore.Headless.Host;
using Xunit;

namespace RynthSidecar.Tests;

public class OwnCastLineTests
{
    /// <summary>A host the test plays: every action asked for gets the next id.</summary>
    private sealed class CastingHost : IMirrorHost
    {
        public long NextId = 41;
        public Welcome Welcome { get; } = new() { Feeds = new[] { MirrorLink.ChatLinesFeed } };

        public Task<CallResult> Call(string op, PluginValue args) =>
            Task.FromResult(CallResult.Ok(op == "act.request" ? PluginValue.From(NextId++) : PluginValue.Null));
    }

    private sealed class Sink : IRequestSink
    {
        public MirrorLink? Link;
        public void Request(WorldRequest request) => Link!.Request(request);
    }

    private static HostEvent Line(uint type, string text, long? action = null)
    {
        var data = PluginValue.Map(("type", PluginValue.From((long)type)), ("text", PluginValue.From(text)));
        if (action is long a) data = PluginValue.Map(("type", PluginValue.From((long)type)), ("text", PluginValue.From(text)), ("action", PluginValue.From(a)));
        return new HostEvent("chat.line", data);
    }

    [Fact]
    public void The_spell_bars_lines_for_the_sidecars_own_cast_never_reach_the_plugins_and_the_players_own_do()
    {
        var fx = new Fixture();
        var sink = new Sink();
        var fed = new FedSession(() => fx.Now, sink);
        var link = new MirrorLink(fed, Array.Empty<string>());
        sink.Link = link;
        var host = new CastingHost();
        link.Start(host);
        foreach (RecordedFrame f in fx.Frames)
        {
            fx.Now = f.T;
            foreach (byte[] m in f.Received) fed.Received(m);
            foreach (byte[] m in f.Sent) fed.Sent(m);
            fed.Facts(new FrameFacts(f.T / 1000.0, f.Server, f.Selection, f.Place));
        }
        var logged = new List<string>();
        var ctx = new HostContext(fed, "rynthbot", null, null) { LogSink = logged.Add };
        var plugins = BridgeTable.Host(ctx, fed, out _);
        string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), Path.Combine(dir, "fakeai.dll"));
        Assert.True(plugins.Load(Path.Combine(dir, "fakeai.dll")));
        var bridge = new HostBridge(ctx, plugins);
        bridge.Tick();
        long frame = 1;
        void Frame(params HostEvent[] events)
        {
            link.OnFrame(host, new MirrorFrame { N = frame++, Events = events });
            bridge.Tick();
        }
        List<string> Heard() => logged.Where(l => l.StartsWith("[Plugin] fakeai: chat ", StringComparison.Ordinal))
            .Select(l => l["[Plugin] fakeai: chat ".Length..]).ToList();

        // The plugin's cast goes out as magic.cast; the host answers its id.
        uint spell = fed.World.Player.SpellBook.First();
        using (ctx.Enter())
            Assert.True(ctx.ActCast(fed.World.Objects.Values.First(o => o.IsCreature && o.Id != fed.World.Player.Id && (o.Desc.DescriptionFlags & 0x8) == 0).Id, (int)spell));
        // RynthCore's host's own cast (not the plugins' slot) goes at once; a tick passes before the answer.
        bridge.Tick();
        // Every call out answered, the cast's among them (the link's own start-up calls answer too).
        Assert.True(SpinWait.SpinUntil(() => link.Unanswered == 0, TimeSpan.FromSeconds(30)), "the host's answer");
        Frame();
        long cast = host.NextId - 1;
        // The frame after: the spell bar's line and a refusal for that cast, a refusal for another action, the
        // player's own cast, and the server's line.
        Frame(
            Line(26, "Casting Flame Bolt I", cast),
            Line(0x1A, "You must select a suitable target before casting this spell", cast),
            Line(0x1A, "You do not have all of this spell's components", cast + 100),
            Line(26, "Casting Heal Self I"),
            Line(0x1A, "You do not have all of this spell's components"));
        Assert.Equal(3, Heard().Count);
        Assert.DoesNotContain(Heard(), l => l.Contains("Flame Bolt", StringComparison.Ordinal));
        Assert.DoesNotContain(Heard(), l => l.Contains("suitable target", StringComparison.Ordinal));
        Assert.Contains(Heard(), l => l.EndsWith("Casting Heal Self I", StringComparison.Ordinal));
        Assert.Equal(2, Heard().Count(l => l.EndsWith("You do not have all of this spell's components", StringComparison.Ordinal)));
        Assert.Equal(2, link.OwnCastLines);
    }
}
