using RynthLinkBridge;
using Xunit;

namespace RynthLinkBridge.Tests;

public class MovementTests
{
    [Fact]
    public void A_key_is_held_once_and_let_go_once()
    {
        var m = new Movement();
        Assert.Equal("nav.motion", Assert.Single(m.Key(Movement.RunForward, true, true)).Name);
        Assert.Empty(m.Key(Movement.RunForward, true, true));
        Assert.Equal("nav.release", Assert.Single(m.Key(Movement.RunForward, false, true)).Name);
        Assert.Empty(m.Key(Movement.RunForward, false, true));
        Assert.Equal(2, m.NoOps);
    }

    [Fact]
    public void Walking_is_a_motion_with_walk_set()
    {
        var c = Assert.Single(new Movement().Key(Movement.WalkForward, true, false));
        Assert.True(c.Args["args"]["walk"].AsBool());
        Assert.Equal("forward", c.Args["args"].GetString("kind"));
    }

    [Fact]
    public void Ready_stops_and_lets_go_of_the_run()
    {
        var calls = new Movement().Key(Movement.Ready, true, true);
        Assert.Equal(new[] { "nav.stop", "nav.autorun" }, new[] { calls[0].Name, calls[1].Name });
    }

    [Fact]
    public void The_run_lock_is_asked_for_again_when_a_held_motion_ends_while_running()
    {
        var m = new Movement();
        m.AutoRun(true);
        m.Key(Movement.TurnLeft, true, true);
        m.Holding("turn_left", 7);
        var again = Assert.Single(m.Ended("nav.motion", 7));
        Assert.Equal("nav.autorun", again.Name);
        Assert.True(again.Args["args"]["on"].AsBool());
        // The key the ended motion held is no longer held: pressing it again holds it again.
        Assert.Single(m.Key(Movement.TurnLeft, true, true));
    }

    [Fact]
    public void A_jump_holds_the_controls_its_speed_points_along()
    {
        var c = Assert.Single(Movement.Jump(0.5f, 0f, 4f));
        Assert.Equal("nav.jump", c.Name);
        Assert.Equal(500, c.Args["args"]["ms"].AsInt64());
        Assert.Equal("forward", c.Args["args"].GetString("direction"));
        Assert.False(c.Args["args"]["walk"].AsBool());
        var up = Assert.Single(Movement.Jump(1f, 0f, 0f));
        Assert.False(up.Args["args"].ContainsKey("direction"));
    }
}
