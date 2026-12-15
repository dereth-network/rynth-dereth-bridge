// The world's name for a sidecar that attached after the server named the world: the message stream carries the
// name once, as the connection starts, and a sidecar that missed it takes the host's (session.info's). Without one,
// RynthInventory never files the character (it waits for the world's name) and RynthDefective's files go nameless.
// The account the same way: the character list's, else the host's, for the plugins' GetAccountName.

using System.Runtime.InteropServices;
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
                ? PluginValue.Map(("phase", PluginValue.From("in_world")), ("world", PluginValue.From("RynthSix")),
                    ("account", PluginValue.From("player1876")))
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
                if (streamNamesIt || BitConverter.ToUInt32(m, 0) is not (Opcode.ServerName or Opcode.CharacterList)) fed.Received(m);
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

    /// <summary>
    /// The plugins read the player's own account (GetAccountName), as the engine reads the client's: the character
    /// list's, else the host's (session.info's) for a sidecar that attached after it; the config's name stands in only
    /// until one is known. RynthInventory files each character under it, so one account's characters aren't
    /// listed with another's.
    /// </summary>
    [Theory]
    [InlineData(true, SyntheticLogin.Account)]
    [InlineData(false, "player1876")]
    public void The_plugins_read_the_players_own_account(bool streamNamesIt, string account)
    {
        var (fed, _, _) = Attached(streamNamesIt);
        Assert.Equal(account, fed.Account);

        // The sidecar's host over that source, with the stand-in RynthAi, before the account is known to it.
        string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), Path.Combine(dir, "fakeai.dll"));
        using var rig = new HostRig(new SidecarConfig { Account = "dereth", Plugins = { Path.Combine(dir, "fakeai.dll") } }, fed, null, null, () => 0);
        var logged = new List<string>();
        rig.Context.LogSink = logged.Add;
        string Asked()
        {
            using var scope = rig.Context.Enter();
            IntPtr command = rig.Plugins!.FindExport("RynthAi", "RynthPluginApplyRemoteCommand");
            IntPtr a = Marshal.StringToHGlobalAnsi("account"), v = Marshal.StringToHGlobalAnsi("");
            unsafe { ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)command)(a, v); }
            Marshal.FreeHGlobal(a);
            Marshal.FreeHGlobal(v);
            return logged.Last(l => l.StartsWith("[Plugin] fakeai: account ", StringComparison.Ordinal))["[Plugin] fakeai: account ".Length..];
        }
        Assert.Equal("dereth", Asked());
        // Each frame the sidecar hands the plugins' context the source's account.
        rig.AccountIs(fed.Account);
        Assert.Equal(account, Asked());
        rig.AccountIs("");
        Assert.Equal(account, Asked());
    }
}
