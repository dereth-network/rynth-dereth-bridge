// Each game action Rynth asks for (SEND_ACTION's type and payload, in the server's own layout) read
// and turned into Dereth plugin-contract calls: the typed actions the game's own interface would make
// for the same gesture. Nothing Rynth sends reaches the server as bytes; a type this file doesn't know
// is refused.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using RemotePlugin.Sdk;

namespace RynthLinkBridge;

/// <summary>One call of the contract: its operation and arguments.</summary>
public sealed record ContractCall(string Op, PluginValue Args)
{
    /// <summary>The action's name for an <c>act.request</c>, else the operation's.</summary>
    public string Name => Op == "act.request" ? Args.GetString("action") ?? Op : Op;
}

/// <summary>
/// What became of one game action: the calls to make (none for one Dereth does by itself), or why it
/// can't be done.
/// </summary>
public sealed record DecodedAction(uint Type, IReadOnlyList<ContractCall> Calls, string? Refusal, string? Note)
{
    public bool Refused => Refusal != null;
}

public static class GameActions
{
    // The action types, as RynthLink's SPEC.md lists them and rynth-host sends them.
    public const uint MeleeAttack = 0x0008, MissileAttack = 0x000A, Talk = 0x0015, PutItemInContainer = 0x0019,
        GetAndWield = 0x001A, DropItem = 0x001B, RaiseVital = 0x0044, RaiseAttribute = 0x0045, RaiseSkill = 0x0046,
        TrainSkill = 0x0047, CastUntargeted = 0x0048, CastTargeted = 0x004A, ChangeCombatMode = 0x0053,
        StackableMerge = 0x0054, StackableSplitToContainer = 0x0055, Tell = 0x005D, VendorBuy = 0x005F,
        VendorSell = 0x0060, TeleToLifestone = 0x0063, Identify = 0x00C8, Give = 0x00CD, NoLongerViewing = 0x0195,
        CancelAttack = 0x01B7, QueryHealth = 0x01BF, Emote = 0x01DF, SoulEmote = 0x01E1, TradeOpen = 0x01F6,
        TradeClose = 0x01F7, TradeAdd = 0x01F8, TradeAccept = 0x01FA, TradeDecline = 0x01FB, TradeReset = 0x0204,
        ConfirmationResponse = 0x0275, Salvage = 0x027D;

    /// <summary>
    /// The kind of a sent game action: a cast is one whether or not it names a target (Dereth casts a
    /// self spell on the player), and an attack one whether melee or missile (by what is wielded).
    /// </summary>
    public static uint Kind(uint type) => type switch
    {
        CastUntargeted => CastTargeted,
        MissileAttack => MeleeAttack,
        _ => type,
    };

    /// <summary>
    /// The kind of game action the client sends for one Rynth asked for: as <see cref="Kind"/>, but a
    /// corpse or chest is closed by using it, as the game's own close button does.
    /// </summary>
    public static uint Sends(uint type) => type == NoLongerViewing ? Use : Kind(type);

    /// <summary>The uses and casts: Rynth counts the character busy for each until the server's use-done.</summary>
    public static bool TakesBusy(uint type) => type is Use or UseWithTarget or CastUntargeted or CastTargeted;

    public const uint UseWithTarget = 0x0035, Use = 0x0036;

    /// <summary>Reads <paramref name="payload"/> as action <paramref name="type"/>'s.</summary>
    public static DecodedAction Decode(uint type, ReadOnlySpan<byte> payload)
    {
        var r = new Reader(payload);
        try
        {
            return type switch
            {
                MeleeAttack or MissileAttack => One(type, Act("combat.attack",
                    ("target", r.U32()), ("height", Height(r.U32())), ("power", Unit(r.F32())))),
                Talk => One(type, Chat(r.Str())),
                PutItemInContainer => Move(type, r.U32(), r.U32(), r.I32()),
                GetAndWield => One(type, Act("items.wield", ("id", r.U32()))),
                DropItem => One(type, Act("items.drop", ("id", r.U32()))),
                UseWithTarget => One(type, Act("act.use_on", ("item", r.U32()), ("target", r.U32()))),
                Use => One(type, Act("act.use", ("id", r.U32()))),
                RaiseVital => Raise(type, "character.raise_vital", r.U32(), r.U32()),
                RaiseAttribute => Raise(type, "character.raise_attribute", r.U32(), r.U32()),
                RaiseSkill => Raise(type, "character.raise_skill", r.U32(), r.U32()),
                TrainSkill => One(type, Act("character.train_skill", ("id", r.U32()))),
                CastUntargeted => One(type, Act("magic.cast", ("spell", r.U32()))),
                CastTargeted => Cast(type, r.U32(), r.U32()),
                // The contract has peace and fighting; which stance comes is what the character holds.
                ChangeCombatMode => One(type, Act("combat.set_mode", ("mode", r.U32() == 1 ? "peace" : "combat"))),
                StackableMerge => One(type, Act("items.merge", ("id", r.U32()), ("target", r.U32()), ("count", r.I32()))),
                StackableSplitToContainer => Split(type, r.U32(), r.U32(), r.I32(), r.I32()),
                Tell => TellLine(type, r.Str(), r.Str()),
                VendorBuy => Buy(type, ref r),
                VendorSell => Sell(type, ref r),
                TeleToLifestone => One(type, Chat("/lifestone")),
                Identify => One(type, Act("act.appraise", ("id", r.U32()))),
                Give => One(type, Act("items.give", ("target", r.U32()), ("id", r.U32()), ("count", r.I32()))),
                NoLongerViewing => One(type, Act("act.close_container", ("id", r.U32()))),
                CancelAttack => One(type, Act("combat.stop")),
                // Dereth asks for a creature's health itself whenever it is selected.
                QueryHealth => new DecodedAction(type, Array.Empty<ContractCall>(), null,
                    "Dereth asks for a selected creature's health itself"),
                Emote => One(type, Chat("/emote " + r.Str())),
                SoulEmote => One(type, Chat("/me " + r.Str())),
                TradeOpen => One(type, Act("trade.open", ("id", r.U32()))),
                TradeClose => One(type, Act("trade.close")),
                // The host puts the item in the next free place on the player's side.
                TradeAdd => One(type, Act("trade.add", ("id", r.U32()))),
                TradeAccept => One(type, Act("trade.accept")),
                TradeDecline => One(type, Act("trade.decline")),
                TradeReset => One(type, Act("trade.reset")),
                ConfirmationResponse => Confirm(type, r.U32(), r.U32(), r.U32()),
                Salvage => SalvageItems(type, ref r),
                _ => Refuse(type, $"Dereth has no action for game action 0x{type:X4}"),
            };
        }
        catch (ShortPayloadException)
        {
            return Refuse(type, $"game action 0x{type:X4}'s payload is {payload.Length} bytes, too short to read");
        }
    }

    private static DecodedAction Move(uint type, uint item, uint container, int placement)
    {
        var args = new List<(string, PluginValue)> { ("id", item), ("container", container) };
        // The server's place counts from 0, the contract's slot from 1.
        if (placement >= 0) args.Add(("slot", placement + 1));
        return One(type, Act("items.move", args.ToArray()));
    }

    private static DecodedAction Split(uint type, uint stack, uint container, int placement, int amount)
        => One(type, Act("items.split", ("id", stack), ("count", amount), ("container", container)));

    private static DecodedAction Cast(uint type, uint target, uint spell)
        => target == 0 ? One(type, Act("magic.cast", ("spell", spell))) : One(type, Act("magic.cast", ("spell", spell), ("target", target)));

    /// <summary>A raise names experience to spend; the contract raises by one level at its cost.</summary>
    private static DecodedAction Raise(uint type, string action, uint stat, uint experience)
        => new(type, new[] { Act(action, ("id", stat)) }, null, $"raised one level (Rynth named {experience} experience)");

    private static DecodedAction TellLine(uint type, string message, string target)
        => One(type, Chat($"/tell {target}, {message}"));

    private static DecodedAction Confirm(uint type, uint confirmationType, uint context, uint accept)
        => One(type, Act("act.confirm", ("question", context), ("yes", accept != 0)));

    private static DecodedAction Buy(uint type, ref Reader r)
    {
        r.U32();   // the vendor: the open one
        uint count = r.U32();
        if (count == 0 || count > 1024) return Refuse(type, $"a buy of {count} items");
        var rows = new List<PluginValue>();
        for (uint i = 0; i < count; i++)
        {
            int amount = (int)(r.U32() & 0xFFFFFF);
            uint id = r.U32();
            rows.Add(PluginValue.Map(("id", id), ("count", Math.Max(1, amount))));
        }
        return One(type, Act("vendor.buy", ("items", PluginValue.List(rows))));
    }

    private static DecodedAction Sell(uint type, ref Reader r)
    {
        r.U32();   // the vendor: the open one
        uint count = r.U32();
        if (count == 0 || count > 1024) return Refuse(type, $"a sale of {count} items");
        var ids = new List<PluginValue>();
        for (uint i = 0; i < count; i++)
        {
            r.U32();   // the stack's size: the whole stack is sold
            ids.Add(r.U32());
        }
        return One(type, Act("vendor.sell", ("ids", PluginValue.List(ids))));
    }

    private static DecodedAction SalvageItems(uint type, ref Reader r)
    {
        uint tool = r.U32();
        uint count = r.U32();
        if (count == 0 || count > 1024) return Refuse(type, $"a salvage of {count} items");
        var ids = new List<PluginValue>();
        for (uint i = 0; i < count; i++) ids.Add(r.U32());
        return One(type, Act("items.salvage", ("ids", PluginValue.List(ids)), ("tool", tool)));
    }

    public static ContractCall Act(string action, params (string Key, PluginValue Value)[] args)
        => new("act.request", PluginValue.Map(("action", action), ("args", PluginValue.Map(args))));

    private static ContractCall Chat(string text) => new("chat.send", PluginValue.Map(("text", text)));

    private static DecodedAction One(uint type, ContractCall call) => new(type, new[] { call }, null, null);

    private static DecodedAction Refuse(uint type, string why) => new(type, Array.Empty<ContractCall>(), why, null);

    private static string Height(uint h) => h switch { 1 => "high", 3 => "low", _ => "medium" };

    private static double Unit(float v) => float.IsFinite(v) ? Math.Round(Math.Clamp(v, 0f, 1f), 4) : 0.5;

    private sealed class ShortPayloadException : Exception { }

    /// <summary>The server's layout: little-endian numbers, and its string (a u16 length, Latin-1, zeros to a multiple of 4).</summary>
    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _b;
        private int _at;

        public Reader(ReadOnlySpan<byte> b)
        {
            _b = b;
            _at = 0;
        }

        private ReadOnlySpan<byte> Take(int n)
        {
            if (_at + n > _b.Length) throw new ShortPayloadException();
            ReadOnlySpan<byte> s = _b.Slice(_at, n);
            _at += n;
            return s;
        }

        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public float F32() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));

        public string Str()
        {
            int start = _at;
            int length = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            string text = Encoding.Latin1.GetString(Take(length));
            int used = _at - start;
            int pad = (4 - used % 4) % 4;
            if (_at + pad <= _b.Length) _at += pad;
            return text;
        }
    }
}
