// ============================================================================
//  rynth-sidecar - ContractActions.cs
//  Each request the fed session hands out, as calls of the plugin contract: an action goes
//  through `act.request` with the action's own name and arguments (`act.use`, `items.move`,
//  `magic.cast`, `nav.face`, ...), a chat line through `chat.send` or `chat.print`. The host
//  carries each out under its own queue, pacing and world policy, and its outcome comes back
//  in the message stream (use-done, weenie errors, the item's new place), which the world
//  model already reads.
//
//  A request with no contract operation maps to no call (Calls is empty) and says why: the
//  sidecar logs it, and its slot still answers as it does (the request was asked for). The
//  raises and trains go through the sidecar's trainer instead (MirrorRunner).
// ============================================================================

using RemotePlugin.Sdk;
using RynthCore.Headless.Messages;

namespace RynthSidecar;

public static class ContractActions
{
    public sealed record Mapping(IReadOnlyList<(string Op, PluginValue Args)> Calls, string? Gap);

    /// <summary>The chat kinds of the contract's chat lines, by type number (0 to 26).</summary>
    public static readonly string[] ChatKinds =
    {
        "default", "all_channels", "speech", "tell", "tell_sent", "system", "combat", "magic", "channel", "channel_sent",
        "social", "social_sent", "emote", "advancement", "abuse", "help", "appraisal", "spellcasting", "allegiance",
        "fellowship", "world_broadcast", "combat_enemy", "combat_self", "recall", "craft", "salvaging", "error",
    };

    public static Mapping Map(WorldRequest r)
    {
        switch (r.Op)
        {
            case "Use": return One(Act("act.use", ("id", r.U32("obj"))));
            case "UseOn": return One(Act("act.use_on", ("item", r.U32("source")), ("target", r.U32("target"))));
            case "Identify": return One(Act("act.appraise", ("id", r.U32("obj"))));
            case "QueryHealth": return None("no health query of its own: the host asks for a creature's health when it is selected (act.select)");
            case "SetCombatMode":
                return One(Act("combat.set_mode", ("mode", r.U32("mode") == CombatMode.NonCombat ? "peace" : "combat")));
            case "Cast":
                return r.U32("target") == 0
                    ? One(Act("magic.cast", ("spell", r.U32("spell"))))
                    : One(Act("magic.cast", ("spell", r.U32("spell")), ("target", r.U32("target"))));
            case "MeleeAttack":
                return One(Act("combat.attack", ("target", r.U32("target")), ("height", Height(r.U32("height"))), ("power", Unit(r.F32("power")))));
            case "MissileAttack":
                return One(Act("combat.attack", ("target", r.U32("target")), ("height", Height(r.U32("height"))), ("power", Unit(r.F32("accuracy")))));
            case "CancelAttack": return One(Act("combat.stop"));
            case "MoveItem":
                return One(Act("items.move", ("id", r.U32("item")), ("container", r.U32("container")), ("slot", r.I32("placement") + 1)));
            case "Wield": return One(Act("items.wield", ("id", r.U32("item"))));
            case "Drop": return One(Act("items.drop", ("id", r.U32("item"))));
            case "Salvage":
                return One(Act("items.salvage", ("ids", PluginValue.List(((uint[])r["items"]!).Select(i => PluginValue.From(i)))), ("tool", r.U32("tool"))));
            case "Give": return One(Act("items.give", ("id", r.U32("item")), ("target", r.U32("target")), ("count", r.I32("amount"))));
            case "Merge": return One(Act("items.merge", ("id", r.U32("from")), ("target", r.U32("to")), ("count", r.I32("amount"))));
            case "Split": return One(Act("items.split", ("id", r.U32("stack")), ("count", r.I32("amount")), ("container", r.U32("container"))));
            case "StopViewing": return One(Act("act.close_container", ("id", r.U32("container"))));
            case "ConfirmationResponse": return One(Act("act.confirm", ("question", r.U32("context")), ("yes", r.Bool("accept"))));
            case "Say": return One(Send(r.Str("text")));
            case "Tell": return One(Send($"/tell {r.Str("target")}, {r.Str("message")}"));
            case "Emote": return One(Send("/emote " + r.Str("text")));
            case "SoulEmote": return One(Send("/me " + r.Str("text")));
            case "SendChatLine": return One(Send(r.Str("line")));
            case "Print":
                return One(("chat.print", PluginValue.Map(("text", r.Str("text")), ("style", Kind(r.I32("chatType"))))));
            case "Select":
                return r.U32("obj") == 0 ? One(Act("act.clear_selection")) : One(Act("act.select", ("id", r.U32("obj"))));
            case "SetAutoRun": return One(Act("nav.autorun", ("on", r.Bool("on"))));
            case "SetDriveMotion":
            {
                string? kind = MotionKind(r.U32("motion"));
                if (kind == null) return One(Act("nav.stop"));
                // Held as a player holds the key: no time, until nav.release lets that control go.
                if (!r.Bool("on")) return One(Act("nav.release", ("kind", kind)));
                return One(Act("nav.motion", ("kind", kind), ("walk", !r.Bool("run"))));
            }
            case "StopCompletely": return new Mapping(new[] { Act("nav.stop"), Act("nav.autorun", ("on", false)) }, null);
            // RynthCore sets the heading on the body at once, whatever the angle: so does the contract's at-once face.
            case "FaceHeading": return One(Act("nav.face", ("heading", (double)r.F32("heading")), ("at_once", true)));
            case "Jump": return One(Jump(r.F32("extent"), r.F32("vx"), r.F32("vy")));
            case "Lifestone": return One(Send("/lifestone"));
            case "VendorBuy":
            {
                uint[] ids = (uint[])r["items"]!;
                int[] counts = (int[])r["counts"]!;
                var rows = ids.Select((id, i) => PluginValue.Map(("id", id), ("count", Math.Max(1, counts[i]))));
                return One(Act("vendor.buy", ("items", PluginValue.List(rows))));
            }
            case "VendorSell":
                return One(Act("vendor.sell", ("ids", PluginValue.List(((uint[])r["items"]!).Select(i => PluginValue.From(i))))));
            case "Raise": return None("raised through the sidecar's trainer, a rank at a time");
            case "TrainSkill": return None("trained through the sidecar's trainer");
            case "Unread": return None(r.Str("why"));
            case "TradeOpen": return One(Act("trade.open", ("id", r.U32("target"))));
            // The host puts it in the next free place on the player's side, as slot 0 asks.
            case "TradeAdd": return One(Act("trade.add", ("id", r.U32("item"))));
            case "TradeAccept": return One(Act("trade.accept"));
            case "TradeDecline": return One(Act("trade.decline"));
            case "TradeReset": return One(Act("trade.reset"));
            case "TradeClose": return One(Act("trade.close"));
            default: return None("no mapping for " + r.Op);
        }
    }

    public static string Kind(int chatType) => chatType >= 0 && chatType < ChatKinds.Length ? ChatKinds[chatType] : "default";

    private static (string, PluginValue) Act(string action, params (string Key, PluginValue Value)[] args)
        => ("act.request", PluginValue.Map(("action", action), ("args", PluginValue.Map(args))));

    private static (string, PluginValue) Send(string text) => ("chat.send", PluginValue.Map(("text", text)));

    private static Mapping One((string, PluginValue) call) => new(new[] { call }, null);
    private static Mapping None(string why) => new(Array.Empty<(string, PluginValue)>(), why);

    private static string Height(uint h) => h switch { 1 => "high", 3 => "low", _ => "medium" };
    private static double Unit(float v) => float.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0.5;

    public static string? MotionKind(uint motion) => motion switch
    {
        MotionCommand.WalkForward or MotionCommand.RunForward => "forward",
        MotionCommand.WalkBackwards => "backward",
        MotionCommand.TurnRight => "turn_right",
        MotionCommand.TurnLeft => "turn_left",
        MotionCommand.SideStepRight => "strafe_right",
        MotionCommand.SideStepLeft => "strafe_left",
        _ => null,
    };

    /// <summary>A jump of extent 0..1 (a second's charge is a full one), the way the launch velocity points; straight up when it has no ground speed.</summary>
    private static (string, PluginValue) Jump(float extent, float vx, float vy)
    {
        int ms = (int)Math.Round(Math.Clamp(float.IsFinite(extent) ? extent : 0, 0, 1) * 1000);
        float ground = MathF.Sqrt(vx * vx + vy * vy);
        if (!float.IsFinite(ground) || ground < 0.1f) return Act("nav.jump", ("ms", ms));
        double heading = (Math.Atan2(vx, vy) * 180 / Math.PI + 360) % 360;
        return Act("nav.jump", ("ms", ms), ("heading", heading), ("direction", "forward"), ("walk", ground < MotionCommand.RunSpeed * 0.9f));
    }
}
