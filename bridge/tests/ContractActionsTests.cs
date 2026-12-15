// Requests as contract calls: the action's own name and arguments through act.request, chat through
// chat.send and chat.print, and a named gap where the contract has no operation.

using RemotePlugin.Sdk;
using RynthCore.Headless.Messages;
using Xunit;

namespace RynthSidecar.Tests;

public class ContractActionsTests
{
    private static (string Op, PluginValue Args) Single(WorldRequest r) => Assert.Single(ContractActions.Map(r).Calls);

    [Fact]
    public void A_use_is_act_use_through_act_request()
    {
        var (op, args) = Single(WorldRequest.Of("Use", ("obj", 0x7BB6600Eu)));
        Assert.Equal("act.request", op);
        Assert.Equal(PluginValue.Map(("action", "act.use"), ("args", PluginValue.Map(("id", 0x7BB6600Eu)))), args);
    }

    [Fact]
    public void A_move_counts_its_slot_from_one_as_the_contract_does()
    {
        var (_, args) = Single(WorldRequest.Of("MoveItem", ("item", 5u), ("container", 6u), ("placement", 0)));
        Assert.Equal("items.move", args.GetString("action"));
        Assert.Equal(1, args["args"]["slot"].AsInt64());
        Assert.Equal(6, args["args"]["container"].AsInt64());
    }

    [Theory]
    [InlineData(CombatMode.NonCombat, "peace")]
    [InlineData(CombatMode.Melee, "combat")]
    [InlineData(CombatMode.Magic, "combat")]
    public void A_combat_mode_is_peace_or_combat(uint mode, string expected)
    {
        var (_, args) = Single(WorldRequest.Of("SetCombatMode", ("mode", mode)));
        Assert.Equal("combat.set_mode", args.GetString("action"));
        Assert.Equal(expected, args["args"].GetString("mode"));
    }

    [Fact]
    public void A_self_cast_names_no_target()
    {
        var (_, args) = Single(WorldRequest.Of("Cast", ("spell", 2u), ("target", 0u)));
        Assert.Equal("magic.cast", args.GetString("action"));
        Assert.False(args["args"].ContainsKey("target"));
    }

    [Fact]
    public void A_held_key_is_a_motion_held_with_no_time_until_that_control_is_released()
    {
        var (_, held) = Single(WorldRequest.Of("SetDriveMotion", ("motion", MotionCommand.TurnLeft), ("on", true), ("run", true)));
        Assert.Equal("nav.motion", held.GetString("action"));
        Assert.Equal("turn_left", held["args"].GetString("kind"));
        Assert.False(held["args"]["walk"].AsBool());
        Assert.False(held["args"].ContainsKey("ms"));
        var (_, released) = Single(WorldRequest.Of("SetDriveMotion", ("motion", MotionCommand.TurnLeft), ("on", false), ("run", true)));
        Assert.Equal("nav.release", released.GetString("action"));
        Assert.Equal("turn_left", released["args"].GetString("kind"));
    }

    [Fact]
    public void Clearing_the_selection_and_closing_a_container_are_their_own_actions()
    {
        var (_, clear) = Single(WorldRequest.Of("Select", ("obj", 0u)));
        Assert.Equal("act.clear_selection", clear.GetString("action"));
        var (_, close) = Single(WorldRequest.Of("StopViewing", ("container", 0x80000011u)));
        Assert.Equal("act.close_container", close.GetString("action"));
        Assert.Equal(0x80000011, close["args"]["id"].AsInt64());
    }

    [Fact]
    public void A_turn_to_a_heading_is_set_at_once_as_RynthCore_sets_it()
    {
        var (_, args) = Single(WorldRequest.Of("FaceHeading", ("heading", 135f)));
        Assert.Equal("nav.face", args.GetString("action"));
        Assert.Equal(135.0, args["args"]["heading"].AsDouble(), 6);
        Assert.True(args["args"]["at_once"].AsBool());
    }

    [Fact]
    public void A_standing_jump_has_no_heading_and_a_running_one_leaps_the_way_it_runs()
    {
        var (_, up) = Single(WorldRequest.Of("Jump", ("extent", 0.5f), ("vx", 0f), ("vy", 0f), ("vz", 4f)));
        Assert.Equal(500, up["args"]["ms"].AsInt64());
        Assert.False(up["args"].ContainsKey("heading"));
        var (_, east) = Single(WorldRequest.Of("Jump", ("extent", 1f), ("vx", 4f), ("vy", 0f), ("vz", 4f)));
        Assert.Equal(90.0, east["args"]["heading"].AsDouble(), 6);
        Assert.Equal("forward", east["args"].GetString("direction"));
    }

    [Fact]
    public void A_line_no_plugin_took_goes_to_the_chat_bar_as_typed()
    {
        var (op, args) = Single(WorldRequest.Of("SendChatLine", ("line", "/tell Someone, hi")));
        Assert.Equal("chat.send", op);
        Assert.Equal("/tell Someone, hi", args.GetString("text"));
    }

    [Fact]
    public void A_plugins_line_is_printed_in_its_chat_kind()
    {
        var (op, args) = Single(WorldRequest.Of("Print", ("text", "hi"), ("chatType", 5)));
        Assert.Equal("chat.print", op);
        Assert.Equal("system", args.GetString("style"));
    }

    [Theory]
    [InlineData("QueryHealth")]
    [InlineData("Forget")]
    public void A_request_the_contract_has_no_operation_for_is_a_named_gap(string op)
    {
        var m = ContractActions.Map(WorldRequest.Of(op, ("obj", 1u), ("container", 1u)));
        Assert.Empty(m.Calls);
        Assert.False(string.IsNullOrEmpty(m.Gap));
    }

    [Fact]
    public void Stopping_completely_stops_the_movement_and_lets_go_of_the_run_lock()
    {
        var calls = ContractActions.Map(WorldRequest.Of("StopCompletely")).Calls;
        Assert.Equal(new[] { "nav.stop", "nav.autorun" }, calls.Select(c => c.Args.GetString("action")));
        Assert.False(calls[1].Args["args"]["on"].AsBool());
    }
}
