// The game's clock where Rynth's plugins read it: the sidecar's host writes the server's time into acclient's
// game clock (ClockPage) before each tick, and Rynth's own clock reads the hour from it. DerethClock is compiled
// here from RynthSuite's source: the calendar RynthAi's getgame* meta functions and RynthDefective's day and
// night share (476.25 s an hour, 16 hours a day, Dawnsong at hour 4 and Evensong at 12).

using RynthCore.Plugin.Shared;
using Xunit;

namespace RynthSidecar.Tests;

public sealed class GameClockTests
{
    private const double Hour = 476.25;

    // Rynth's calendar starts its day (Darktide, hour 0) where the game's time plus its offset, 3,600 s past a
    // whole number of days, is a whole number of 7,620 s days: at 7,620 k - 3,600.
    private const double Darktide = 7620.0 * 40_753 - 3600;

    [Fact]
    public void The_host_sets_the_game_clock_to_the_servers_time_and_rynths_clock_reads_its_hour()
    {
        long now = 0;
        var fed = new FedSession(() => now, new RequestLog());
        using var rig = new HostRig(new SidecarConfig { Account = "rynthbot" }, fed, null, null, () => now);
        Assert.True(ClockPage.Writable(), ClockPage.Describe());

        // Before the server has said its time, the clock is not written.
        ClockPage.SetGameTime(1);
        rig.Tick();
        Assert.Equal(1, ClockPage.GameTime());

        // Half past Dawnsong, as the server says it in a frame's facts: by day.
        double dawnsong = Darktide + 4.5 * Hour;
        fed.Facts(new FrameFacts(0, dawnsong, null, null));
        rig.Tick();
        Assert.Equal(dawnsong, ClockPage.GameTime(), 6);
        DerethNow at = DerethClock.At(ClockPage.GameTime());
        Assert.Equal((4, "Dawnsong", true), (at.Hour, at.HourName, at.IsDay));

        // The clock runs on between the server's syncs: 30 real minutes later it is Midsong.
        now += 30 * 60 * 1000;
        rig.Tick();
        Assert.Equal(dawnsong + 1800, ClockPage.GameTime(), 3);
        at = DerethClock.At(ClockPage.GameTime());
        Assert.Equal((8, "Midsong"), (at.Hour, at.HourName));

        // The server's next sync wins: Evensong, the night's first hour.
        double evensong = Darktide + 12.25 * Hour;
        fed.Facts(new FrameFacts(1800, evensong, null, null));
        rig.Tick();
        at = DerethClock.At(ClockPage.GameTime());
        Assert.Equal((12, "Evensong", false), (at.Hour, at.HourName, at.IsDay));
        Assert.Equal("Day", at.Next);
    }

    [Fact]
    public void The_clock_is_written_only_to_a_page_this_process_may_write()
    {
        ClockPage.Hold();
        Assert.True(ClockPage.Writable(), ClockPage.Describe());
        Assert.False(ClockPage.SetGameTime(0));
        Assert.False(ClockPage.SetGameTime(double.NaN));
        Assert.True(ClockPage.SetGameTime(Darktide));
        Assert.Equal(0, DerethClock.At(ClockPage.GameTime()).Hour);
    }
}
