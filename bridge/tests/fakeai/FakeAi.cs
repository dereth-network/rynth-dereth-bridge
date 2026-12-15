// RynthAi's exports for the faces, standing in: a meta of one file and one rule, a route of two
// points, a loot profile of two rules, the damage learned on one monster, one weapon and one consumable, an
// idle item tool, two Lua scripts, a radar snapshot a test sets; each command logged.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ImGuiNET;
using RynthCore.PluginSdk;

namespace FakeAi;

public static unsafe class Exports
{
    private static IntPtr _log;
    private static IntPtr _context, _settingsDrawer, _invokeChat, _iconTexture, _setPanelOpen;
    /// <summary>The plugin API as RynthAi reads it (its vendor and trade calls go through this).</summary>
    private static RynthCoreHost? _host;
    private static uint _iconObject;
    private static bool _iconSaid, _slotSaid;
    private static readonly HashSet<string> DrawersSaid = new();
    private static IntPtr _json;
    private static int _polls;
    private static readonly IntPtr Name = Marshal.StringToHGlobalAnsi("RynthAi");

    /// <summary>The meta the editor shows: one file, loaded, and one rule in the Default state.</summary>
    public const string Meta = """
        {"EnableMeta":true,"CurrentState":"Default","CurrentMetaPath":"/metas/stand-in.af",
         "Files":[{"Path":"/metas/stand-in.af","Display":"stand-in"}],"States":["Default"],
         "Rules":[{"State":"Default","Condition":0,"Action":0,"Enabled":true,"Name":"the stand-in rule"}]}
        """;

    private static void Log(string line)
    {
        if (_log == IntPtr.Zero) return;
        IntPtr s = Marshal.StringToHGlobalAnsi(line);
        try { ((delegate* unmanaged[Cdecl]<IntPtr, void>)_log)(s); }
        finally { Marshal.FreeHGlobal(s); }
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginInit", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int Init(RynthCoreApiNative* api)
    {
        _log = api->LogFn;
        _context = api->ImGuiContext;
        _settingsDrawer = api->RenderSettingsDrawerFn;
        _invokeChat = api->InvokeChatParserFn;
        _iconTexture = api->GetIconTextureFn;
        _setPanelOpen = api->SetPanelOpenFn;
        _host = new RynthCoreHost(*api);
        _nav3d = "";
        _castAsk = null;
        _iconObject = 0;
        _iconSaid = false;
        _slotSaid = false;
        if (_iconTexture != IntPtr.Zero) Log("fakeai: the host draws icons");
        DrawersSaid.Clear();
        // Each test loads the stand-in afresh, but the process keeps one copy of its statics.
        _polls = _navPolls = _lootPolls = _damagePolls = _itemsPolls = _itemToolPolls = _luaPolls = _settingsPolls = _radarPolls = 0;
        if (_radarJson != IntPtr.Zero) Marshal.FreeHGlobal(_radarJson);
        _radarJson = IntPtr.Zero;
        // As RynthAi: the transient-text game event (a locked door's line) on RynthPluginOnServerMessage.
        if (_host is { HasServerMessages: true } h)
            Log($"fakeai: server messages -> {h.SetServerMessageInterest(ReadOnlySpan<uint>.Empty, new uint[] { RynthCore.PluginSdk.Net.GameEventType.TransientString })}");
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginShutdown", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Shutdown() { }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginName", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetName() => Name;

    /// <summary>The meta as UTF-8 JSON; the previous answer's buffer is freed, as RynthAi does.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetMetaJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetMetaJson()
    {
        if (_json != IntPtr.Zero) Marshal.FreeCoTaskMem(_json);
        _json = Marshal.StringToCoTaskMemUTF8(Meta);
        if (_polls++ == 0) Log("fakeai: meta asked for");
        return _json;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginSendMetaCommand", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void SendMetaCommand(IntPtr json) => Log("fakeai: command " + Marshal.PtrToStringUTF8(json));

    private static IntPtr _navJson;
    private static int _navPolls;

    /// <summary>The route the nav editor shows: two points, loaded.</summary>
    public const string Nav = """
        {"ActiveNavName":"stand-in route","NavStatusLine":"","NavigationEnabled":true,"RouteType":1,"ActiveNavIndex":0,
         "NavFiles":["stand-in route"],
         "Points":[{"Idx":0,"Type":"Point","Desc":"first","NS":42.1,"EW":33.6,"Z":0},
                   {"Idx":1,"Type":"Point","Desc":"second","NS":42.2,"EW":33.7,"Z":0}]}
        """;

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetNavJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetNavJson()
    {
        if (_navJson != IntPtr.Zero) Marshal.FreeCoTaskMem(_navJson);
        _navJson = Marshal.StringToCoTaskMemUTF8(Nav);
        if (_navPolls++ == 0) Log("fakeai: route asked for");
        return _navJson;
    }

    private static IntPtr _settingsJson;
    private static int _settingsPolls;

    /// <summary>RynthAi's settings: a profile loaded (an empty answer means none is), the rest its defaults.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetSettingsJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetSettingsJson()
    {
        if (_settingsJson == IntPtr.Zero) _settingsJson = Marshal.StringToCoTaskMemUTF8("""{"EnableFPSLimit":false,"TargetFPSFocused":60}""");
        if (_settingsPolls++ == 0) Log("fakeai: settings asked for");
        return _settingsJson;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginSetSettingsJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void SetSettingsJson(IntPtr json) => Log("fakeai: settings " + Marshal.PtrToStringUTF8(json));

    private static IntPtr _lootJson, _lootRuleJson, _lootVocabJson;
    private static int _lootPolls;

    /// <summary>The loot profile the loot editor shows: one file, two rules.</summary>
    public const string Loot = """
        {"Revision":1,"Path":"/loot/stand-in.utl","FileName":"stand-in.utl","Format":"utl","Exists":true,
         "Files":[{"Path":"/loot/stand-in.utl","Display":"stand-in.utl"}],
         "Rules":[{"Name":"keep pyreals","Enabled":true,"Action":1,"Summary":"object class is money","Conditions":1},
                  {"Name":"sell the rest","Enabled":true,"Action":3,"Summary":"anything","Conditions":0}]}
        """;

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginLootEditRevision", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int LootEditRevision() => 1;

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetLootEditJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetLootEditJson()
    {
        if (_lootJson == IntPtr.Zero) _lootJson = Marshal.StringToCoTaskMemUTF8(Loot);
        if (_lootPolls++ == 0) Log("fakeai: loot profile asked for");
        return _lootJson;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetLootEditRuleJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetLootEditRuleJson(int index)
    {
        if (_lootRuleJson != IntPtr.Zero) Marshal.FreeCoTaskMem(_lootRuleJson);
        _lootRuleJson = Marshal.StringToCoTaskMemUTF8(index is 0 or 1
            ? $$"""{"Index":{{index}},"Name":"rule {{index}}","Enabled":true,"Action":1,"Conditions":[]}"""
            : """{"Index":-1}""");
        return _lootRuleJson;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetLootEditVocabJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetLootEditVocabJson()
    {
        if (_lootVocabJson == IntPtr.Zero)
            _lootVocabJson = Marshal.StringToCoTaskMemUTF8(
                """{"Actions":[{"Id":1,"Name":"Keep"},{"Id":2,"Name":"Salvage"},{"Id":3,"Name":"Sell"},{"Id":4,"Name":"Read"},{"Id":10,"Name":"Keep #"}]}""");
        return _lootVocabJson;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginSendLootEditCommand", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void SendLootEditCommand(IntPtr json) => Log("fakeai: loot command " + Marshal.PtrToStringUTF8(json));

    private static IntPtr _damageJson, _monstersJson;
    private static int _damagePolls;

    /// <summary>What the damage panel shows: the Default line and one monster, fought with one weapon.</summary>
    public const string Damage = """
        [{"wcid":0,"name":"Default","wid":0,"weapon":"","elem":"","tier":0,"hp":0,"hpManual":false,"crit":0,"critN":0,
          "noncrit":0,"noncritN":0,"casts":0,"kills":0,"key":"default","isDefault":true},
         {"wcid":1234,"name":"Stand-in Drudge","wid":77,"weapon":"Stand-in Sword","elem":"Slash","tier":0,"hp":120,
          "hpManual":false,"crit":40.5,"critN":3,"noncrit":20.25,"noncritN":12,"casts":0,"kills":4,"key":"1234/77/Slash/0"}]
        """;

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetMonsterDamageJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetMonsterDamageJson()
    {
        if (_damageJson == IntPtr.Zero) _damageJson = Marshal.StringToCoTaskMemUTF8(Damage);
        if (_damagePolls++ == 0) Log("fakeai: monster damage asked for");
        return _damageJson;
    }

    /// <summary>The monster rules: Default only.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetMonstersJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetMonstersJson()
    {
        if (_monstersJson == IntPtr.Zero)
            _monstersJson = Marshal.StringToCoTaskMemUTF8("""{"rules":[{"Name":"Default","Priority":1}],"items":[],"currentTargetName":"","captured":{}}""");
        return _monstersJson;
    }

    private static IntPtr _itemsJson, _itemToolJson;
    private static int _itemsPolls, _itemToolPolls;

    /// <summary>The items panel's lists: one weapon, one consumable, mana tapping off.</summary>
    public const string Items = """
        {"weapons":[{"id":77,"name":"Stand-in Sword","element":"Slash","action":"Weapon","kind":"Melee"}],
         "consumables":[{"id":88,"name":"Stand-in Healing Kit","type":"HealthKit"}],
         "enableManaTapping":false,"manaTapMinMana":2500,"manaStoneKeepCount":5,"currentTargetName":"","missingIds":[]}
        """;

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetItemsJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetItemsJson()
    {
        if (_itemsJson == IntPtr.Zero) _itemsJson = Marshal.StringToCoTaskMemUTF8(Items);
        if (_itemsPolls++ == 0) Log("fakeai: items asked for");
        return _itemsJson;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginSetItemsJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void SetItemsJson(IntPtr json) => Log("fakeai: items set " + Marshal.PtrToStringUTF8(json));

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginAddSelectedWeapon", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void AddSelectedWeapon() => Log("fakeai: items add weapon");

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginAddSelectedShield", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void AddSelectedShield() => Log("fakeai: items add shield");

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginAddSelectedConsumable", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void AddSelectedConsumable() => Log("fakeai: items add consumable");

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginCleanItems", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void CleanItems() => Log("fakeai: items clean");

    /// <summary>The item tool as RynthAi answers before a character is in the world: nothing picked or running,
    /// the profile not loaded, every field it sends.</summary>
    public const string ItemTool =
        "{\"chest\":{\"name\":\"\",\"key\":\"\",\"status\":\"Idle.\",\"running\":false,\"looted\":0,\"relockSec\":125,\"relockSeen\":false,\"relockMin\":1,\"relockMax\":600,\"relockReady\":false},\"give\":{\"item\":\"\",\"target\":\"\",\"status\":\"Idle.\",\"running\":false,\"given\":0,\"amount\":0,\"everySec\":0,\"amountMax\":1000000,\"everyMax\":86400,\"rounds\":0,\"units\":0,\"nextInSec\":0}}";

    /// <summary>The item tool: nothing picked, nothing running.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetItemToolJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetItemToolJson()
    {
        if (_itemToolJson == IntPtr.Zero)
            _itemToolJson = Marshal.StringToCoTaskMemUTF8(
                ItemTool);
        if (_itemToolPolls++ == 0) Log("fakeai: item tool asked for");
        return _itemToolJson;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginItemToolCommand", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void ItemToolCommand(IntPtr words) => Log("fakeai: item tool " + Marshal.PtrToStringUTF8(words));

    private static IntPtr _luaJson;
    private static int _luaPolls;

    /// <summary>The Lua scripts (RynthLua's payload; the faces fall back to RynthAi's exports): two, one running.</summary>
    public const string Lua = """
        {"Running":true,"ScriptName":"hello","Status":"running","Scripts":["hello","farewell"],"Console":"hi\n","ConsoleSeq":1,
         "ScriptInfos":[{"Name":"hello","Running":true,"Autostart":"none","Description":"says hi"},
                        {"Name":"farewell","Running":false,"Autostart":"none","Description":"says bye"}],
         "Selected":"hello","RunningCount":1,"RynthAi":true,"LoggedIn":true,"LiveReload":false}
        """;

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetLuaJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetLuaJson()
    {
        if (_luaJson == IntPtr.Zero) _luaJson = Marshal.StringToCoTaskMemUTF8(Lua);
        if (_luaPolls++ == 0) Log("fakeai: lua asked for");
        return _luaJson;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginSendLuaCommand", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void SendLuaCommand(IntPtr json) => Log("fakeai: lua command " + Marshal.PtrToStringUTF8(json));

    /// <summary>A server message it asked for, read as RynthAi reads one: its opcode, event type and, for the
    /// transient-text event, its line.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginOnServerMessage", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnServerMessage(uint opcode, byte* data, int length)
    {
        var msg = RynthCore.PluginSdk.Net.ServerMessage.FromCallback(opcode, data, length);
        string text = msg.IsGameEvent && msg.EventType == RynthCore.PluginSdk.Net.GameEventType.TransientString
            && RynthCore.PluginSdk.Net.SystemText.TryParse(msg.EventBody, true, out var t) ? " " + t.Text : "";
        Log(FormattableString.Invariant($"fakeai: server message 0x{opcode:X4} event 0x{msg.EventType:X4}{text}"));
    }

    /// <summary>A vendor's window opened (and each list sent again), as RynthAi's AutoVendor hears it: logged.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginOnVendorOpen", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnVendorOpen(uint vendorId) => Log(FormattableString.Invariant($"fakeai: vendor open 0x{vendorId:X8}"));

    /// <summary>The vendor's window closed: logged.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginOnVendorClose", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnVendorClose(uint vendorId) => Log(FormattableString.Invariant($"fakeai: vendor close 0x{vendorId:X8}"));

    /// <summary>A chat window line, as RynthAi hears it: its type and text, logged.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginOnChatWindowText", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void OnChatWindowText(IntPtr text, int chatType, int* eat) =>
        Log(FormattableString.Invariant($"fakeai: chat {chatType} {Marshal.PtrToStringUni(text)}"));

    /// <summary>A remote command, logged; "radar" sets the radar snapshot (a test's, built from its world), "chat"
    /// invokes a chat line.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginApplyRemoteCommand", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void ApplyRemoteCommand(IntPtr action, IntPtr value)
    {
        string? a = Marshal.PtrToStringAnsi(action), v = Marshal.PtrToStringAnsi(value);
        if (a == "chat" && _invokeChat != IntPtr.Zero)
        {
            // A chat line as RynthAi invokes one ("/rc dashboard classic" when its dashboard switches looks).
            IntPtr line = Marshal.StringToHGlobalUni(v ?? "");
            try { ((delegate* unmanaged[Cdecl]<IntPtr, int>)_invokeChat)(line); }
            finally { Marshal.FreeHGlobal(line); }
            return;
        }
        if (a == "cast")
        {
            // "<target>|<spell>": a cast RynthAi decides on its next tick (Tick asks for it there).
            string[] kv = (v ?? "").Split('|');
            _castAsk = (uint.Parse(kv[0], Inv), int.Parse(kv[1], Inv));
            return;
        }
        if (a == "panel")
        {
            // A dashboard button, as RynthAi's calls it: SetPanelOpen("<key>", mode), its answer logged.
            string[] kv = (v ?? "").Split('|');
            int mode = kv.Length > 1 ? int.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture) : 2;
            if (_setPanelOpen == IntPtr.Zero) { Log("fakeai: panel " + kv[0] + " no SetPanelOpen"); return; }
            IntPtr key = Marshal.StringToCoTaskMemUTF8(kv[0]);
            try { Log($"fakeai: panel {kv[0]} {mode} -> {((delegate* unmanaged[Cdecl]<IntPtr, int, int>)_setPanelOpen)(key, mode)}"); }
            finally { Marshal.FreeCoTaskMem(key); }
            return;
        }
        if (a == "icon")
        {
            // The object whose icon the "window:icons" surface draws (a test's, from its world).
            _iconObject = uint.Parse(v ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            return;
        }
        if (a == "radar")
        {
            if (_radarJson != IntPtr.Zero) Marshal.FreeHGlobal(_radarJson);
            _radarJson = Marshal.StringToHGlobalAnsi(v ?? "{}");
            return;
        }
        if (_host is { } who && a == "account")
        {
            // The account, as RynthInventory reads it to file the character.
            Log($"fakeai: account {(who.TryGetAccountName(out string account) ? account : "unknown")}");
            return;
        }
        if (_host is { } served && a is "monster-health" or "server-state" or "vtank" or "salvage-open" or "salvage-add" or "salvage-execute")
        {
            Server(served, a, v ?? "");
            return;
        }
        if (_host is { } host && a != null && (a.StartsWith("vendor", StringComparison.Ordinal) || a.StartsWith("trade", StringComparison.Ordinal) || a is "screen" or "theme" or "nav3d"))
        {
            Commerce(host, a, v ?? "");
            return;
        }
        Log($"fakeai: remote command {a} {v}");
    }

    private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

    private static uint Id(string s) => uint.Parse(s.Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, Inv);

    /// <summary>
    /// RynthAi's other calls on the engine, through RynthCoreHost as RynthAi makes them, each answer logged:
    /// "monster-health" (an id), "server-state", "vtank", and the salvage panel's "salvage-open" (the tool),
    /// "salvage-add" (an item) and "salvage-execute".
    /// </summary>
    private static void Server(RynthCoreHost h, string a, string v)
    {
        switch (a)
        {
            case "monster-health":
                bool read = h.TryGetMonsterHealth(Id(v), out float ratio, out uint age);
                Log(FormattableString.Invariant($"fakeai: monster health {h.HasMonsterHealth} {read} {ratio} {age}"));
                break;
            case "server-state":
                Log($"fakeai: server state {h.HasGetServerStateJson} {(h.TryGetServerStateJson(out string json) ? json : "none")}");
                break;
            case "vtank":
                bool got = h.TryGetVTankState(out bool watching, out bool running, out int seq);
                Log($"fakeai: vtank {h.HasGetVTankState} {got} {watching} {running} {seq}");
                break;
            case "salvage-open":
                Log($"fakeai: salvage panel {h.HasSalvagePanel} open {h.SalvagePanelOpen(Id(v))}");
                break;
            case "salvage-add":
                Log($"fakeai: salvage add {h.SalvagePanelAddItem(Id(v))}");
                break;
            case "salvage-execute":
                Log($"fakeai: salvage execute {h.SalvagePanelExecute()}");
                break;
        }
    }

    /// <summary>
    /// RynthAi's vendor and trade calls, through RynthCoreHost as RynthAi makes them, each answer logged:
    /// "vendor" reads the open vendor, its items and the last request's status; "vendor-buy" buys "id:amount,..."
    /// rows; "vendor-sell" sells "id,..."; "trade" reads the trade and both sides; "trade-open", "trade-add" (an id),
    /// "trade-accept", "trade-decline", "trade-reset" and "trade-close" ask for them.
    /// </summary>
    private static void Commerce(RynthCoreHost h, string a, string v)
    {
        switch (a)
        {
            case "vendor":
                Log($"fakeai: vendor trade {h.HasVendorTrade}");
                if (h.TryGetVendorInfo(out VendorInfo info))
                    Log(FormattableString.Invariant($"fakeai: vendor 0x{info.VendorId:X8} {info.Name} gen {info.Generation} types 0x{info.ItemTypes:X} min {info.MinValue} max {info.MaxValue} magic {info.DealsMagic} rates {info.BuyRate}/{info.SellRate} alt {info.AltCurrencyWcid} {info.AltCurrencyName} {info.AltCurrencyServerCount} have {info.AltCurrencyHave} coins {info.PlayerCoins} items {info.ItemCount} available {info.TradingAvailable} in flight {info.TradeInFlight}"));
                else
                    Log("fakeai: no vendor");
                foreach (VendorItem it in h.GetVendorItems())
                    Log(FormattableString.Invariant($"fakeai: vendor item 0x{it.ObjectId:X8} {it.Name} wcid {it.Wcid} type 0x{it.ItemType:X} icon 0x{it.IconId:X8} amount {it.Amount} stack {it.StackSize}/{it.MaxStackSize} value {it.Value} unit {it.UnitValue} price {it.UnitPrice} burden {it.Burden} unlimited {it.Unlimited} stackable {it.Stackable} slot {it.NeedsContainerSlot}"));
                if (h.TryGetVendorTradeStatus(out VendorTradeStatus st))
                    Log($"fakeai: vendor status {st.RequestId} {st.State} {st.Result} buy {st.IsBuy} 0x{st.VendorId:X8} rows {st.EntryCount} estimate {st.Estimate} {st.Message}");
                else
                    Log("fakeai: no vendor status");
                break;
            case "vendor-buy":
                var rows = v.Split(',').Select(r => r.Split(':')).Select(p => new VendorTradeEntryNative(Id(p[0]), int.Parse(p[1], Inv))).ToList();
                Log($"fakeai: vendor buy -> {h.VendorBuy(0, rows)}");
                break;
            case "vendor-sell":
                Log($"fakeai: vendor sell -> {h.VendorSell(0, v.Split(',').Select(Id).ToList())}");
                break;
            case "trade":
                Log($"fakeai: trade {h.HasTrade}");
                if (h.TryGetTradeState(out TradeState t))
                    Log($"fakeai: trade open {t.IsOpen} you {t.YouAccepted} partner {t.PartnerAccepted} watching {t.Watching} actions {t.ActionsAvailable} gen {t.Generation} seq {t.Sequence} with 0x{t.PartnerId:X8} by 0x{t.InitiatorId:X8} items {t.YourItemCount}/{t.PartnerItemCount} last 0x{t.LastEventType:X4} failures {t.FailureCount} 0x{t.LastFailureItemId:X8} 0x{t.LastFailureReason:X} closed {t.LastCloseReason}");
                Log("fakeai: trade mine " + string.Join(",", h.GetTradeItems(TradeSide.You).Select(i => $"0x{i:X8}")) +
                    " theirs " + string.Join(",", h.GetTradeItems(TradeSide.Partner).Select(i => $"0x{i:X8}")));
                break;
            case "trade-open": Log($"fakeai: trade open -> {h.TradeOpen(Id(v))}"); break;
            case "trade-add": Log($"fakeai: trade add -> {h.TradeAdd(Id(v))}"); break;
            case "trade-accept": Log($"fakeai: trade accept -> {h.TradeAccept()}"); break;
            case "trade-decline": Log($"fakeai: trade decline -> {h.TradeDecline()}"); break;
            case "trade-reset": Log($"fakeai: trade reset -> {h.TradeReset()}"); break;
            case "trade-close": Log($"fakeai: trade close -> {h.TradeClose()}"); break;
            case "screen":
                // "x y z": a point of the player's landblock through the camera; the viewport and the radar.
                Log($"fakeai: screen {h.HasGetViewportSize} {h.HasWorldToScreen} {h.HasGetRadarRect}");
                Log(h.TryGetViewportSize(out uint vw, out uint vh) ? $"fakeai: viewport {vw}x{vh}" : "fakeai: no viewport");
                float[] p = v.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(n => float.Parse(n, Inv)).ToArray();
                Log(h.WorldToScreen(p[0], p[1], p[2], out float sx, out float sy)
                    ? FormattableString.Invariant($"fakeai: on screen at {sx:0.0} {sy:0.0}") : "fakeai: behind the camera");
                Log(h.TryGetRadarRect(out int x0, out int y0, out int x1, out int y1) ? $"fakeai: radar {x0} {y0} {x1} {y1}" : "fakeai: no radar");
                break;
            case "theme":
                Log($"fakeai: theme {h.HasUiTheme} text 0x{h.GetUiColor(RynthUiColor.Text, 0):X8} accent 0x{h.GetUiColor(RynthUiColor.Accent, 0):X8} " +
                    $"unknown 0x{h.GetUiColor((RynthUiColor)99, 0):X8} font {h.GetUiFont(RynthUiFont.Ui14) != IntPtr.Zero} unknown font {h.GetUiFont((RynthUiFont)99) != IntPtr.Zero}");
                break;
            case "nav3d":
                // What the next tick draws in the world: "draw" a line, two rings and a triangle; "clear" a line
                // then its own Nav3DClear; anything else nothing.
                Log($"fakeai: nav3d {h.HasNav3D} {h.HasNav3DTriangle} {h.HasNav3DRingHeight}");
                _nav3d = v;
                break;
            default: Log($"fakeai: remote command {a} {v}"); break;
        }
    }

    private static string _nav3d = "";
    private static (uint Target, int Spell)? _castAsk;

    /// <summary>
    /// Each tick, as RynthAi submits its route's drawing: what the last "nav3d" command asked for; and, as
    /// RynthAi's combat and buff decisions ask for a cast on its tick, the cast a "cast" command set, its answer logged.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginTick", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Tick()
    {
        if (_host is not { } h) return;
        if (_castAsk is { } ask)
        {
            _castAsk = null;
            Log($"fakeai: cast {ask.Spell} -> {h.CastSpell(ask.Target, ask.Spell)}");
        }
        switch (_nav3d)
        {
            case "draw":
                h.Nav3DAddLine(90, 12, 100, 100, 12, 100, 0.25f, 0xC0FFD700);
                h.Nav3DAddRing(95, 12, 105, 3, 0.1f, 0x80FF0000);
                h.Nav3DAddRingEx(95, 12, 105, 30, 0.05f, 4, 0x8000FF00);
                h.Nav3DAddTriangle(90, 12, 100, 92, 12, 100, 90, 12, 102, 0x400000FF);
                break;
            case "clear":
                h.Nav3DAddLine(90, 12, 100, 100, 12, 100, 0.25f, 0xC0FFD700);
                h.Nav3DClear();
                break;
        }
    }

    private static IntPtr _radarJson;
    private static int _radarPolls;

    /// <summary>The radar's snapshot: the one a "radar" command set, else none.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetRadarSnapshot", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetRadarSnapshot(uint mapVersion)
    {
        if (_radarPolls++ == 0) Log("fakeai: radar asked for");
        return _radarJson;
    }

    /// <summary>
    /// RynthAi's own dashboard, standing in (the surface "window:dashboard"): it asks the host for the three
    /// drawers' bodies that show the Settings rows, as RynthAi's drawers do, and says each one's height once.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthPluginRenderEmbed", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int RenderEmbed(byte* surface, float width, float height, float* wantWidth, float* wantHeight)
    {
        if (_context == IntPtr.Zero || surface == null) return 0;
        if (MemoryMarshal.CreateReadOnlySpanFromNullTerminated(surface).SequenceEqual("window:slot"u8))
        {
            // A slot that takes an item dropped on it, as RynthAi's Mini Remote slots do: RynthCore's item payload.
            ImGui.SetCurrentContext(_context);
            ImGui.Button("slot", new Vector2(80, 40));
            Vector2 min = ImGui.GetItemRectMin(), max = ImGui.GetItemRectMax();
            if (!_slotSaid) { _slotSaid = true; Log($"fakeai: slot at {(min.X + max.X) / 2} {(min.Y + max.Y) / 2}"); }
            if (ImGui.BeginDragDropTarget())
            {
                ImGuiPayloadPtr p = ImGui.AcceptDragDropPayload("RYNTH_INV_ITEM");
                if (p.NativePtr != null && p.Data != IntPtr.Zero && p.DataSize >= sizeof(uint)) Log($"fakeai: slot took 0x{*(uint*)p.Data:X8}");
                ImGui.EndDragDropTarget();
            }
            *wantWidth = 120;
            *wantHeight = 80;
            return 1;
        }
        if (MemoryMarshal.CreateReadOnlySpanFromNullTerminated(surface).SequenceEqual("window:icons"u8))
        {
            // An object's icon, as RynthAi's item rows draw one: the host's texture once it's made.
            ImGui.SetCurrentContext(_context);
            IntPtr tex = _iconTexture == IntPtr.Zero || _iconObject == 0 ? IntPtr.Zero
                : ((delegate* unmanaged[Cdecl]<int, uint, IntPtr>)_iconTexture)(1, _iconObject);
            if (tex != IntPtr.Zero)
            {
                ImGui.Image(tex, new Vector2(32, 32));
                if (!_iconSaid) { _iconSaid = true; Log($"fakeai: icon drawn {(ulong)tex}"); }
            }
            else ImGui.TextUnformatted("no icon yet");
            *wantWidth = 120;
            *wantHeight = 80;
            return 1;
        }
        if (!MemoryMarshal.CreateReadOnlySpanFromNullTerminated(surface).SequenceEqual("window:dashboard"u8)) return 0;
        ImGui.SetCurrentContext(_context);
        foreach (string key in new[] { "pinned", "patrol", "ranges" })
        {
            ImGui.TextUnformatted(key);
            float h = -1;
            if (_settingsDrawer != IntPtr.Zero)
            {
                byte[] k = System.Text.Encoding.UTF8.GetBytes(key + "\0");
                fixed (byte* p = k)
                    h = ((delegate* unmanaged[Cdecl]<byte*, float, float, int, float>)_settingsDrawer)(p, width - 20, 0, 0);
            }
            if (h > 0 && DrawersSaid.Add(key)) Log($"fakeai: drawer {key} drawn");
        }
        *wantWidth = 360;
        *wantHeight = 560;
        return 1;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginSendNavCommand", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void SendNavCommand(IntPtr json) => Log("fakeai: nav command " + Marshal.PtrToStringUTF8(json));
}
