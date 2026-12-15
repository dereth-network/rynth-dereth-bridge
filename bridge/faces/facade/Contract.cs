// What the faces ask of the host through the plugin contract itself, not the host's world model: the open
// vendor (vendor.info) and buying from it (vendor.buy), the game's own pages (retail_ui.open, close and pages),
// and what the player carries on the pointer (the frame fact drag) and drops on a face (ui.dropped). The sidecar
// answers it over its link to the host.

using System;
using System.Collections.Generic;
using System.Linq;
using RynthCore.Faces;

namespace RynthCore.Faces
{
    /// <summary>One row of the open vendor's stock, as vendor.info gives it.</summary>
    public sealed record VendorRow(uint Id, string Name, int Amount, bool Unlimited, uint Wcid, uint Icon, uint Type,
        int Stack, int MaxStack, int Value, int Burden, bool PackSlot);

    /// <summary>The open vendor, as vendor.info gives it: its rates, its currency (wcid 0: pyreals) and its stock.</summary>
    public sealed record VendorFacts(uint Id, string Name, float BuyRate, float SellRate, uint CurrencyWcid,
        string CurrencyName, int ServerCount, long Money, IReadOnlyList<VendorRow> Stock);

    /// <summary>The host's side of the plugin contract, as the faces use it.</summary>
    public interface IHostContract
    {
        /// <summary>The open vendor, or null.</summary>
        VendorFacts? Vendor { get; }

        /// <summary>
        /// Buy rows of the open vendor's stock (vendor.buy): false when it couldn't be asked; else
        /// <paramref name="done"/> is told later whether the vendor took it, and why not.
        /// </summary>
        bool Buy(uint vendor, IReadOnlyList<(uint Id, int Count)> rows, Action<bool, string> done);

        /// <summary>The game's own pages the host has, each with whether it is open.</summary>
        IReadOnlyDictionary<string, bool> Pages { get; }

        /// <summary>Open or close one of the game's own pages (retail_ui.open, retail_ui.close).</summary>
        bool SetPage(string page, bool open);

        /// <summary>The game object the player carries on the pointer, 0 for none.</summary>
        uint Dragging { get; }
    }

    public static partial class FacesHost
    {
        /// <summary>The host's side of the plugin contract, for the faces that need it; null: none.</summary>
        public static IHostContract? Contract { get; set; }

        /// <summary>Where the pointer is for a drop being taken, else null (the faces' own pointer).</summary>
        internal static (float X, float Y)? DropAt { get; private set; }

        /// <summary>
        /// The player let go of <paramref name="obj"/> over the faces' windows at (x, y) (ui.dropped): a face that
        /// takes drops there takes it at its next draw, as when the engine's drop reaches it. True when one did.
        /// </summary>
        public static bool Dropped(uint obj, float x, float y)
        {
            DropAt = (x, y);
            try { return RynthCore.Engine.ImGuiBackend.UiDropTargets.TryClaim(obj, 0, out _); }
            finally { DropAt = null; }
        }

        /// <summary>The pointer, as a drop target asks for it: where a drop is being taken, else the faces' own pointer.</summary>
        internal static bool TryCursor(out int x, out int y)
        {
            if (DropAt is { } at)
            {
                (x, y) = ((int)at.X, (int)at.Y);
                return true;
            }
            (x, y) = ((int)Pointer.X, (int)Pointer.Y);
            return true;
        }

        /// <summary>
        /// At the start of each ImGui frame, before any window: <paramref name="obj"/> is the item the player carries
        /// from the host's windows over these (0 for none, or once it was let go over them). It goes to ImGui as
        /// the engine's item drag, so a plugin's own drop targets (RynthAi's Mini Remote slots) take it as they take
        /// a drag from the client's inventory: ImGui delivers it to the target under the pointer on the first frame
        /// it isn't carried any more.
        /// </summary>
        public static void CarryDrag(uint obj)
        {
            if (obj != 0) RynthCore.Engine.ImGuiBackend.ItemDragBridge.NotePopOutDrag(obj);
            else RynthCore.Engine.ImGuiBackend.ItemDragBridge.EndPopOutDrag();
            RynthCore.Engine.ImGuiBackend.ItemDragBridge.SubmitMainFrame(ImGuiNET.ImGui.GetIO());
        }

        /// <summary>Where the pointer last was over the faces' windows (the host's input, in their pixels).</summary>
        public static System.Numerics.Vector2 Pointer { get; set; }
    }
}

namespace RynthCore.Engine.Compatibility
{
    /// <summary>The open vendor and buying from it, through the contract (the engine reads the client's vendor window).</summary>
    internal static partial class VendorTrade
    {
        private static VendorFacts? _seen;
        private static VendorSnapshot? _snapshot;
        private static uint _seq;
        private static (uint Seq, int State, int Result, string Message) _status;
        private static readonly object StatusLock = new();

        /// <summary>The open vendor while buying from it is possible, else null.</summary>
        public static VendorSnapshot? TradableSnapshot
        {
            get
            {
                VendorFacts? v = FacesHost.Contract?.Vendor;
                if (v == null) return null;
                if (!ReferenceEquals(v, _seen))
                {
                    _seen = v;
                    _snapshot = Snapshot(v);
                }
                return _snapshot;
            }
        }

        private static VendorSnapshot Snapshot(VendorFacts v) => new()
        {
            VendorId = v.Id,
            Name = v.Name,
            BuyRate = v.BuyRate,
            SellRate = v.SellRate,
            AltCurrencyWcid = v.CurrencyWcid,
            AltCurrencyName = v.CurrencyName,
            AltCurrencyServerCount = v.CurrencyWcid != 0 ? v.ServerCount : -1,
            ProfileRead = true,
            ItemsComplete = true,
            LayoutVerified = true,
            Items = v.Stock.Select(r => new VendorItemInfo
            {
                ObjectId = r.Id,
                Wcid = r.Wcid,
                ItemType = r.Type,
                IconId = r.Icon,
                Amount = r.Unlimited ? -1 : r.Amount,
                StackSize = r.Stack,
                MaxStackSize = r.MaxStack > 1 ? r.MaxStack : 0,
                Value = r.Value,
                Burden = r.Burden,
                Bitfield = r.PackSlot ? 0x800000u : 0,
                Name = r.Name,
            }).ToArray(),
        };

        public static bool IsVendorItem(uint id) => id != 0 && TradableSnapshot?.Find(id) != null;

        /// <summary>What the player can pay this vendor with, as the host says: pyreals, or the vendor's currency.</summary>
        public static long MoneyFor(VendorSnapshot snap) => FacesHost.Contract?.Vendor?.Money ?? -1;

        public static string CurrencyName(VendorSnapshot snap) =>
            snap.AltCurrencyWcid == 0 ? "pyreals" : (snap.AltCurrencyName.Length > 0 ? snap.AltCurrencyName : $"wcid {snap.AltCurrencyWcid}");

        /// <summary>The price of one of <paramref name="item"/>, as the vendor charges it.</summary>
        internal static int UnitPrice(VendorItemInfo item, float sellRate) =>
            (int)Math.Min(int.MaxValue, VendorRatePolicy.PlayerPaysForStack(sellRate, item.ItemType, Math.Max(0, item.UnitValue)));

        /// <summary>
        /// Cost, pack slots and burden of buying <paramref name="amount"/> of <paramref name="item"/>, as the server
        /// makes it: stackables in full stacks, others one each; a limited listing at least its whole price.
        /// </summary>
        internal static void EstimateBuy(VendorItemInfo item, int amount, float sellRate,
            out long cost, out long slots, out bool containerSlot, out long burden)
        {
            long unitValue = Math.Max(0, item.UnitValue);
            containerSlot = item.NeedsContainerSlot;
            if (item.Stackable)
            {
                long max = item.MaxStackSize, full = amount / max, rem = amount % max;
                cost = full * VendorRatePolicy.PlayerPaysForStack(sellRate, item.ItemType, unitValue * max)
                       + (rem > 0 ? VendorRatePolicy.PlayerPaysForStack(sellRate, item.ItemType, unitValue * rem) : 0);
                slots = full + (rem > 0 ? 1 : 0);
            }
            else
            {
                cost = amount * VendorRatePolicy.PlayerPaysForStack(sellRate, item.ItemType, unitValue);
                slots = amount;
            }
            burden = amount * (long)Math.Max(0, item.UnitBurden);
            if (!item.Unlimited)
            {
                cost = Math.Max(cost, VendorRatePolicy.PlayerPaysForStack(sellRate, item.ItemType, Math.Max(0, item.Value)));
                slots = Math.Max(slots, 1);
                burden = Math.Max(burden, Math.Max(0, item.Burden));
            }
        }

        /// <summary>
        /// Buy from the open vendor through the host (vendor.buy). The request's state, as LastStatus tells it:
        /// 2 sent, then 3 done (result 1 accepted, 2 refused), or 4 refused at once.
        /// </summary>
        public static uint RequestBuy(uint vendorId, ReadOnlySpan<uint> ids, ReadOnlySpan<int> amounts, bool echo = false)
        {
            uint seq;
            lock (StatusLock) seq = ++_seq;
            IHostContract? host = FacesHost.Contract;
            if (host == null || ids.Length == 0 || ids.Length != amounts.Length || TradableSnapshot?.VendorId != vendorId)
            {
                SetStatus(seq, 4, 0, "The vendor isn't open to buy from.");
                return seq;
            }
            var rows = new List<(uint, int)>(ids.Length);
            for (int i = 0; i < ids.Length; i++) rows.Add((ids[i], amounts[i]));
            SetStatus(seq, 2, 0, "Buying...");
            bool asked = host.Buy(vendorId, rows, (ok, why) =>
                SetStatus(seq, 3, ok ? 1 : 2, ok ? "Bought." : (why.Length > 0 ? why : "The vendor refused.")));
            if (!asked) SetStatus(seq, 4, 0, "The host couldn't ask the vendor.");
            return seq;
        }

        private static void SetStatus(uint seq, int state, int result, string message)
        {
            lock (StatusLock)
                if (seq >= _status.Seq) _status = (seq, state, result, message);
        }

        /// <summary>The last request's state: 2 sent, 3 done (result 1 accepted, 2 refused), 4 refused.</summary>
        public static (uint Seq, int State, int Result, string Message) LastStatus()
        {
            lock (StatusLock) return _status;
        }
    }

    /// <summary>
    /// The client's own panels by RynthCore's numbers, opened and closed through the host's pages
    /// (retail_ui.open and close): the inventory, the character, the spellbook and the rest.
    /// </summary>
    internal static partial class AcPanels
    {
        public enum Op { Toggle = 0, Open = 1, Close = 2 }

        /// <summary>RynthCore's panel numbers and the host's page each is.</summary>
        private static readonly Dictionary<uint, string> PageOf = new()
        {
            [3] = "character_info", [4] = "effects", [5] = "effects", [7] = "inventory", [10] = "options",
            [11] = "character", [12] = "social", [13] = "spellbook", [14] = "help", [16] = "map", [25] = "quests",
        };

        public static bool CanToggle => FacesHost.Contract is { } c && c.Pages.Count > 0;

        public static string Status => FacesHost.Contract == null ? "no host" : CanToggle ? "the host's pages" : "the host has no pages";

        public static bool Enqueue(uint id, Op op)
        {
            IHostContract? host = FacesHost.Contract;
            if (host == null || !PageOf.TryGetValue(id, out string? page) || !host.Pages.TryGetValue(page, out bool open))
                return false;
            bool want = op switch { Op.Open => true, Op.Close => false, _ => !open };
            return host.SetPage(page, want);
        }
    }
}
