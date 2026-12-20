// ============================================================================
//  rynth-sidecar - Requests.cs
//  Each game action RynthCore's host builds (a type and its payload, in the server's own
//  layout) read back into the request it stands for ("Use", "Cast", "MoveItem", ...), which
//  ContractActions turns into the client's own typed actions. The host builds the payloads
//  itself (GameActions, its vendor, trade and training areas), so this reads exactly those.
//  A type this doesn't know, or a payload too short for it, is no request, and says why.
// ============================================================================

using System.Buffers.Binary;
using System.Text;
using RynthCore.Headless.Messages;

namespace RynthSidecar;

public static class Requests
{
    // The types the host's own areas send (vendor, trade, training) and the chat ones GameSession builds by number.
    public const uint Tell = 0x005D, VendorBuy = 0x005F, VendorSell = 0x0060, Emote = 0x01DF, SoulEmote = 0x01E1,
        RaiseVital = 0x0044, RaiseAttribute = 0x0045, RaiseSkill = 0x0046, TrainSkill = 0x0047,
        TradeOpen = 0x01F6, TradeClose = 0x01F7, TradeAdd = 0x01F8, TradeAccept = 0x01FA, TradeDecline = 0x01FB,
        TradeReset = 0x0204;

    /// <summary>
    /// The ranks the plugin asked to raise, for the raise being sent now (the host's raise sends only the experience
    /// they cost; the client raises a rank at a time). Set around the host's own raise (BridgeTable).
    /// </summary>
    [ThreadStatic] public static uint PendingRanks;

    /// <summary>The request game action <paramref name="type"/> stands for, or null with the reason.</summary>
    public static WorldRequest? Read(uint type, ReadOnlySpan<byte> payload, out string? why)
    {
        why = null;
        var r = new Reader(payload);
        try
        {
            switch (type)
            {
                case ActionType.Use: return Of("Use", ("obj", r.U32()));
                case ActionType.UseWithTarget: return Of("UseOn", ("source", r.U32()), ("target", r.U32()));
                case ActionType.IdentifyObject: return Of("Identify", ("obj", r.U32()));
                case ActionType.QueryHealth: return Of("QueryHealth", ("obj", r.U32()));
                case ActionType.ChangeCombatMode: return Of("SetCombatMode", ("mode", r.U32()));
                case ActionType.CastUntargeted: return Of("Cast", ("spell", r.U32()), ("target", 0u));
                case ActionType.CastTargeted:
                {
                    uint target = r.U32();
                    return Of("Cast", ("spell", r.U32()), ("target", target));
                }
                case ActionType.MeleeAttack: return Of("MeleeAttack", ("target", r.U32()), ("height", r.U32()), ("power", r.F32()));
                case ActionType.MissileAttack: return Of("MissileAttack", ("target", r.U32()), ("height", r.U32()), ("accuracy", r.F32()));
                case ActionType.CancelAttack: return Of("CancelAttack");
                case ActionType.PutItemInContainer: return Of("MoveItem", ("item", r.U32()), ("container", r.U32()), ("placement", r.I32()));
                case ActionType.GetAndWieldItem: return Of("Wield", ("item", r.U32()), ("mask", r.U32()));
                case ActionType.DropItem: return Of("Drop", ("item", r.U32()));
                case ActionType.Salvage:
                {
                    uint tool = r.U32();
                    uint[] items = r.U32s(r.Count());
                    return Of("Salvage", ("tool", tool), ("items", items));
                }
                case ActionType.GiveObjectRequest: return Of("Give", ("target", r.U32()), ("item", r.U32()), ("amount", r.I32()));
                case ActionType.StackableMerge: return Of("Merge", ("from", r.U32()), ("to", r.U32()), ("amount", r.I32()));
                case ActionType.StackableSplitToContainer:
                    return Of("Split", ("stack", r.U32()), ("container", r.U32()), ("placement", r.I32()), ("amount", r.I32()));
                case ActionType.NoLongerViewingContents: return Of("StopViewing", ("container", r.U32()));
                case ActionType.ConfirmationResponse:
                    return Of("ConfirmationResponse", ("type", r.U32()), ("context", r.U32()), ("accept", r.U32() != 0));
                case ActionType.TeleToLifestone: return Of("Lifestone");
                case ActionType.Talk: return Of("Say", ("text", r.Str()));
                case Tell:
                {
                    string message = r.Str();
                    return Of("Tell", ("target", r.Str()), ("message", message));
                }
                case Emote: return Of("Emote", ("text", r.Str()));
                case SoulEmote: return Of("SoulEmote", ("text", r.Str()));
                case VendorBuy:
                {
                    uint vendor = r.U32();
                    int n = r.Count();
                    var ids = new uint[n];
                    var counts = new int[n];
                    for (int i = 0; i < n; i++)
                    {
                        counts[i] = (int)(r.U32() & 0xFFFFFF);
                        ids[i] = r.U32();
                    }
                    return Of("VendorBuy", ("vendor", vendor), ("items", ids), ("counts", counts));
                }
                case VendorSell:
                {
                    uint vendor = r.U32();
                    int n = r.Count();
                    var ids = new uint[n];
                    for (int i = 0; i < n; i++)
                    {
                        r.U32();   // the stack's size: the whole stack is sold
                        ids[i] = r.U32();
                    }
                    return Of("VendorSell", ("vendor", vendor), ("items", ids));
                }
                case RaiseAttribute: return Raise(1, r.U32(), r.U32());
                case RaiseVital: return Raise(2, r.U32(), r.U32());
                case RaiseSkill: return Raise(3, r.U32(), r.U32());
                case TrainSkill: return Of("TrainSkill", ("skill", r.U32()), ("credits", r.U32()));
                case TradeOpen: return Of("TradeOpen", ("target", r.U32()));
                case TradeAdd: return Of("TradeAdd", ("item", r.U32()), ("slot", r.U32()));
                case TradeAccept: return Of("TradeAccept");
                case TradeDecline: return Of("TradeDecline");
                case TradeReset: return Of("TradeReset");
                case TradeClose: return Of("TradeClose");
                default:
                    why = $"no request for game action 0x{type:X4}";
                    return null;
            }
        }
        catch (ShortPayloadException)
        {
            why = $"game action 0x{type:X4}'s payload is {payload.Length} bytes, too short to read";
            return null;
        }
    }

    private static WorldRequest Raise(uint kind, uint stype, uint xp)
    {
        uint ranks = PendingRanks;
        PendingRanks = 0;
        return Of("Raise", ("kind", kind), ("stype", stype), ("xp", xp), ("ranks", ranks == 0 ? 1u : ranks));
    }

    private static WorldRequest Of(string op, params (string, object?)[] args) => WorldRequest.Of(op, args);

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

        /// <summary>A list's length, which must fit in what is left.</summary>
        public int Count()
        {
            uint n = U32();
            if (n > (uint)(_b.Length - _at) / 4) throw new ShortPayloadException();
            return (int)n;
        }

        public uint[] U32s(int n)
        {
            var a = new uint[n];
            for (int i = 0; i < n; i++) a[i] = U32();
            return a;
        }

        public string Str()
        {
            int start = _at;
            int length = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            string text = Encoding.Latin1.GetString(Take(length));
            int pad = (4 - (_at - start) % 4) % 4;
            if (_at + pad <= _b.Length) _at += pad;
            return text;
        }
    }
}
