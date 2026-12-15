// The sidecar ends with its host: a run whose host or link is gone gets a short grace to end by
// itself, one asked to stop a longer one (its end commands and the host's logout), and nothing
// else ends it.

using Xunit;

namespace RynthSidecar.Tests;

public class WatchdogTests
{
    [Fact]
    public void A_gone_host_or_link_ends_the_run_after_a_short_grace()
    {
        Assert.Equal(Watchdog.GoneGraceMs, Watchdog.Due(hostGone: true, linkEnded: false, stopAsked: false)?.GraceMs);
        Assert.Equal(Watchdog.GoneGraceMs, Watchdog.Due(hostGone: false, linkEnded: true, stopAsked: true)?.GraceMs);
    }

    [Fact]
    public void A_stop_gives_the_run_time_for_its_end_commands_and_the_logout()
    {
        var due = Watchdog.Due(hostGone: false, linkEnded: false, stopAsked: true);
        Assert.Equal(Watchdog.StopGraceMs, due?.GraceMs);
        Assert.True(Watchdog.StopGraceMs > Watchdog.GoneGraceMs);
    }

    [Fact]
    public void Nothing_else_ends_the_run()
    {
        Assert.Null(Watchdog.Due(hostGone: false, linkEnded: false, stopAsked: false));
    }
}
