// The world's name for a sidecar that attached after the server named the world: the message stream carries the
// name once, as the connection starts, and a sidecar that missed it takes the host's (session.info's). Without one,
// RynthInventory never files the character (it waits for the world's name) and RynthDefective's files go nameless.

using RemotePlugin.Sdk;
using RynthCore.Headless.Messages;
using Xunit;

namespace RynthSidecar.Tests;

public class WorldNameTests
{
    /// <summary>A host that names its world in session.info.</summary>
    private sealed class NamingHost : IMirrorHost
    {
        public Welcome Welcome { get; } = new() { Feeds = new[] { MirrorLink.ChatLinesFeed } };

        public Task<CallResult> Call(string op, PluginValue args) =>
            Task.FromResult(CallResult.Ok(op == "session.info"
                ? PluginValue.Map(("phase", PluginValue.From("in_world")), ("world", PluginValue.From("RynthSix")))
                : PluginValue.Null));
    }

    private static (FedSession Fed, MirrorLink Link, NamingHost Host) Attached(bool streamNamesIt)
    {
        var fx = new Fixture();
        var fed = new FedSession(() => fx.Now, new RequestLog());
        foreach (RecordedFrame f in fx.Frames)
        {
            fx.Now = f.T;
            foreach (byte[] m in f.Received)
                if (streamNamesIt || BitConverter.ToUInt32(m, 0) != Opcode.ServerName) fed.Received(m);
            fed.Facts(new FrameFacts(f.T / 1000.0, f.Server, f.Selection, f.Place));
        }
        var link = new MirrorLink(fed, Array.Empty<string>());
        var host = new NamingHost();
        link.Start(host);
        Assert.True(SpinWait.SpinUntil(() => link.Unanswered == 0, TimeSpan.FromSeconds(30)), "the host's answers");
        link.OnFrame(host, new MirrorFrame { N = 1 });
        return (fed, link, host);
    }

    [Fact]
    public void A_sidecar_that_missed_the_servers_name_for_the_world_takes_the_hosts()
    {
        var (fed, _, _) = Attached(streamNamesIt: false);
        Assert.Equal("RynthSix", fed.WorldName);
    }

    [Fact]
    public void The_servers_own_name_for_the_world_is_kept()
    {
        var (fed, _, _) = Attached(streamNamesIt: true);
        Assert.Equal(SyntheticLogin.WorldName, fed.WorldName);
    }
}
