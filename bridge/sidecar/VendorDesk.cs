// ============================================================================
//  rynth-sidecar - VendorDesk.cs
//  The open vendor as the faces' Inventory buy box reads it, through the plugin contract: the
//  vendor as vendor.info answers (asked again on each commerce.vendor_opened and vendor_changed,
//  dropped on vendor_closed). The plugins' vendor slots are RynthCore's own, read from the
//  server's messages; this is only what the faces show (HostContract).
//
//  Everything runs on the link's frame thread, as the plugins do.
// ============================================================================

using RemotePlugin.Sdk;
using VendorInfo = RemotePlugin.Sdk.Results.VendorInfo;

namespace RynthSidecar;

public sealed class VendorDesk
{
    private static readonly string[] Events = { "commerce.vendor_opened", "commerce.vendor_changed", "commerce.vendor_closed" };

    private readonly Action<string, PluginValue, Action<CallResult>> _call;
    private bool _started;
    private int _asking;

    /// <param name="call">A call of the contract, its answer handed back on the frame thread.</param>
    public VendorDesk(Action<string, PluginValue, Action<CallResult>> call) => _call = call;

    /// <summary>A desk over the sidecar's link to the host.</summary>
    public static VendorDesk Over(MirrorLink link) => new(link.CallThen);

    /// <summary>The last vendor.info answer that named a vendor, as the host gave it; null with none open.</summary>
    public PluginValue? Answer { get; private set; }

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
                Answer = null;
                break;
        }
    }

    private void Ask()
    {
        int asking = ++_asking;
        _call("vendor.info", PluginValue.EmptyMap, res =>
        {
            if (asking != _asking) return;   // a later read is on its way
            Answer = res.IsOk && res.Value is { } v && Names(v) ? v : null;
        });
    }

    /// <summary>Whether vendor.info's answer names a vendor (its declared record, with an id).</summary>
    public static bool Names(PluginValue v)
    {
        try { return RemotePlugin.Sdk.Results.OpResult.Parse<VendorInfo>("vendor.info", v) is { Id: > 0 }; }
        catch (RemotePlugin.Sdk.Events.EventShapeException) { return false; }
    }
}
