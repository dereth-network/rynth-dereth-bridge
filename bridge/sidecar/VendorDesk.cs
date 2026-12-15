// ============================================================================
//  rynth-sidecar - VendorDesk.cs
//  The open vendor for the plugin API's vendor slots (the headless host's IVendorDesk), through
//  the plugin contract: the vendor as vendor.info reads it (asked again on each
//  commerce.vendor_opened and vendor_changed, dropped on vendor_closed), and a buy or a sale as
//  act.request's vendor.buy and vendor.sell. One buy or sale waits for its answer at a time.
//
//  It tells the plugins as the engine does (its vendor hook): each read that names a vendor is the
//  plugins' OnVendorOpen (the first open and every list sent again), a vendor that goes, or another
//  that takes its place, their OnVendorClose (Opened, Closed: the runner queues them as the host's
//  plugin events). Without them RynthAi's AutoVendor and /ub vendor never see the vendor open.
//
//  A request's status follows the engine's: Sent while the host has it; Done once the host says,
//  Accepted when the action completed, TimedOut when it timed out, AnsweredNoRefresh for any other
//  failure (the server refused it); Refused when it was never asked (no vendor, an item not on its
//  list, one already waiting, or the host refused the call), with the reason.
//
//  Everything runs on the link's frame thread, as the plugins do.
// ============================================================================

using RemotePlugin.Sdk;
using RynthCore.Headless.Host;
using RynthCore.Headless.Session;
using RynthCore.PluginSdk;
using VendorInfo = RemotePlugin.Sdk.Results.VendorInfo;

namespace RynthSidecar;

public sealed class VendorDesk : IVendorDesk
{
    private static readonly string[] Events = { "commerce.vendor_opened", "commerce.vendor_changed", "commerce.vendor_closed" };

    private readonly Action<string, PluginValue, Action<CallResult>> _call;
    private readonly Action<string, PluginValue, Action<bool, string>, Action<string>> _act;
    private readonly Func<uint, int?>? _valueOf;
    private bool _started;
    private uint _generation, _seq;
    private int _asking;

    /// <param name="call">A call of the contract, its answer handed back on the frame thread.</param>
    /// <param name="act">An action through act.request: told whether it completed and why not, or that it was refused at the call.</param>
    /// <param name="valueOf">The value of one of the character's items, when the world knows it (a sale's estimate).</param>
    public VendorDesk(Action<string, PluginValue, Action<CallResult>> call,
        Action<string, PluginValue, Action<bool, string>, Action<string>> act, Func<uint, int?>? valueOf = null)
    {
        _call = call;
        _act = act;
        _valueOf = valueOf;
    }

    /// <summary>A desk over the sidecar's link to the host.</summary>
    public static VendorDesk Over(MirrorLink link, FedSession fed) =>
        new(link.CallThen, (a, args, done, refused) => link.ActThen(a, args, done, refused),
            id => fed.World.Objects.TryGetValue(id, out var o) ? o.Value : null);

    /// <summary>The last vendor.info answer that named a vendor, as the host gave it; null with none open.</summary>
    public PluginValue? Answer { get; private set; }

    public VendorView? Open { get; private set; }
    public bool InFlight { get; private set; }

    /// <summary>A vendor's list was read: the plugins' OnVendorOpen, on its first open and each time it is sent again.</summary>
    public event Action<uint>? Opened;

    /// <summary>The open vendor went, or another took its place: the plugins' OnVendorClose.</summary>
    public event Action<uint>? Closed;

    /// <summary>The plugins hear the vendor open and close as the host's plugin events, as the engine tells them.</summary>
    public void TellPlugins(HostEvents events)
    {
        Opened += id => events.Enqueue(new PluginEvent.VendorOpen(id));
        Closed += id => events.Enqueue(new PluginEvent.VendorClose(id));
    }
    public VendorStatusView? Status { get; private set; }

    /// <summary>Each frame of the link, after its events: once connected, the vendor's events are subscribed.</summary>
    public void OnFrame()
    {
        if (_started) return;
        _started = true;
        foreach (string e in Events) _call("events.subscribe", PluginValue.Map(("event", PluginValue.From(e))), _ => { });
        Ask();
    }

    /// <summary>One of the host's events.</summary>
    public void OnEvent(HostEvent e)
    {
        switch (e.Name)
        {
            case "commerce.vendor_opened":
            case "commerce.vendor_changed":
                Ask();
                break;
            case "commerce.vendor_closed":
                _asking++;   // a read on its way is of the vendor that closed
                Gone();
                break;
        }
    }

    private void Ask()
    {
        int asking = ++_asking;
        _call("vendor.info", PluginValue.EmptyMap, res =>
        {
            if (asking != _asking) return;   // a later read is on its way
            VendorView? read = res.IsOk && res.Value is { } v ? Read(v, _generation + 1) : null;
            if (read == null)
            {
                Gone();
                return;
            }
            if (Open != null && Open.Id != read.Id) Closed?.Invoke(Open.Id);
            Answer = res.Value;
            Open = read;
            _generation++;
            Opened?.Invoke(read.Id);
        });
    }

    /// <summary>No vendor is open (any more): the one that was is closed.</summary>
    private void Gone()
    {
        uint was = Open?.Id ?? 0;
        Open = null;
        Answer = null;
        if (was != 0) Closed?.Invoke(was);
    }

    /// <summary>vendor.info's answer as the open vendor, read as its declared record; null for none or a wrong shape.</summary>
    public static VendorView? Read(PluginValue v, uint generation)
    {
        VendorInfo? info;
        try { info = RemotePlugin.Sdk.Results.OpResult.Parse<VendorInfo>("vendor.info", v); }
        catch (RemotePlugin.Sdk.Events.EventShapeException) { return null; }
        if (info == null) return null;
        var stock = info.Stock.Select(r => new VendorRowView((uint)r.Id, r.Name, (uint)(r.Wcid ?? 0), (uint)(r.Type ?? 0),
            (uint)(r.Icon ?? 0), (int)r.Amount, (int)Math.Max(1, r.Stack ?? 1), (int)(r.MaxStack ?? 0), (int)(r.Value ?? 0),
            (int)r.Price, (int)(r.Burden ?? 0), r.PackSlot ?? false)).ToList();
        return new VendorView((uint)info.Id, info.Name ?? "", generation, (uint)info.Buys.Types,
            (int)(info.Buys.MinValue ?? -1), (int)(info.Buys.MaxValue ?? -1), info.Buys.Magic,
            (float)info.BuyRate, (float)info.SellRate, (uint)(info.Currency?.Wcid ?? 0), info.Currency?.Name ?? "",
            (int)(info.Currency?.ServerCount ?? -1), info.Money, stock);
    }

    public uint Buy(uint vendorId, IReadOnlyList<(uint Id, int Amount)> rows)
    {
        if (Refusal(vendorId, rows.Count, true) is { } why) return Refuse(vendorId, rows.Count, true, why);
        long estimate = 0;
        foreach (var (id, amount) in rows)
        {
            VendorRowView? row = Open!.Stock.FirstOrDefault(r => r.Id == id);
            if (row == null) return Refuse(vendorId, rows.Count, true, $"0x{id:X8} is not on the vendor's list");
            if (amount <= 0) return Refuse(vendorId, rows.Count, true, $"0x{id:X8}: buy at least one");
            estimate += (long)row.UnitPrice * amount;
        }
        var items = rows.Select(r => PluginValue.Map(("id", PluginValue.From((long)r.Id)), ("count", PluginValue.From((long)r.Amount))));
        return Send("vendor.buy", PluginValue.Map(("items", PluginValue.List(items))), rows.Count, true, estimate);
    }

    public uint Sell(uint vendorId, IReadOnlyList<uint> items)
    {
        if (Refusal(vendorId, items.Count, false) is { } why) return Refuse(vendorId, items.Count, false, why);
        long estimate = 0;
        foreach (uint id in items)
            estimate += (long)Math.Floor((_valueOf?.Invoke(id) ?? 0) * Open!.BuyRate);
        var ids = items.Select(i => PluginValue.From((long)i));
        return Send("vendor.sell", PluginValue.Map(("ids", PluginValue.List(ids))), items.Count, false, estimate);
    }

    private string? Refusal(uint vendorId, int count, bool buy)
    {
        if (Open == null) return "no vendor is open";
        if (vendorId != 0 && vendorId != Open.Id) return $"0x{vendorId:X8} is not the vendor that is open";
        if (InFlight) return "a buy or a sale is already waiting for the vendor";
        if (count <= 0) return buy ? "nothing to buy" : "nothing to sell";
        return null;
    }

    private uint Refuse(uint vendorId, int count, bool buy, string why)
    {
        Status = new VendorStatusView(++_seq, VendorTradeState.Refused, VendorTradeResult.None, buy,
            Open?.Id ?? vendorId, count, 0, why);
        return 0;
    }

    private uint Send(string action, PluginValue args, int count, bool buy, long estimate)
    {
        uint id = ++_seq;
        uint vendor = Open!.Id;
        int est = (int)Math.Clamp(estimate, 0, int.MaxValue);
        var sent = new VendorStatusView(id, VendorTradeState.Sent, VendorTradeResult.None, buy, vendor, count, est,
            buy ? "Buying..." : "Selling...");
        Status = sent;
        InFlight = true;
        // The answer is this request's own, whatever was refused while it waited.
        _act(action, args, (ok, why) =>
        {
            InFlight = false;
            Status = sent with
            {
                State = VendorTradeState.Done,
                Result = ok ? VendorTradeResult.Accepted : why == "timeout" ? VendorTradeResult.TimedOut : VendorTradeResult.AnsweredNoRefresh,
                Message = ok ? (buy ? "Bought." : "Sold.") : why,
            };
        }, why =>
        {
            InFlight = false;
            Status = sent with { State = VendorTradeState.Refused, Message = why };
        });
        return id;
    }
}
