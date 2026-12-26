// What the Inventory face and its model ask of the client (the engine reads it from the client's memory and
// sends through its functions): the player's items and their fields, the server's pack order, identify results,
// and the item actions, answered by the host from its world model and sent as the host's own action requests.
// Not here: the Vault (one community server's), the loot window, and covering the retail windows. The
// vendor, the game's pages and drags come through the plugin contract (Contract.cs).

using System;
using System.Collections.Generic;
using System.Numerics;
using RynthCore.Faces;

namespace RynthCore.Faces
{
    /// <summary>An item's description fields, as the Inventory shows them.</summary>
    public struct ItemFacts
    {
        public uint Wcid, Icon, Container, Wielder, ValidLocations, Location, Type, Value, Useability,
            StackSize, MaxStackSize, Bitfield, SpellId;
        public int ItemsCapacity, Burden, MaterialType, Structure, MaxStructure;
        public float Workmanship;
    }

    /// <summary>The player's items and the item actions, as the host knows and sends them.</summary>
    public interface IClientItems
    {
        bool TryReadItem(uint id, out ItemFacts item);
        /// <summary>The ids of the objects in or wielded by <paramref name="container"/>, up to the span; the count.</summary>
        int OwnedIds(uint container, Span<uint> dest);
        bool TryGetOwnership(uint id, out uint container, out uint wielder, out uint location);
        /// <summary>One of the player's attributes: <paramref name="raw"/> its base, else buffed.</summary>
        bool TryGetAttribute(uint id, uint attribute, bool raw, out uint value);
        /// <summary>An owned container with no room for another item.</summary>
        bool IsContainerFull(uint container);
        bool HasAppraisal(uint id);
        /// <summary>The spells an identify gave the object, up to the array's length; the count, -1 when none.</summary>
        int SpellIds(uint id, uint[] into);
        bool TryGetBool(uint id, uint property, out bool value);
        bool TryGetDouble(uint id, uint property, out double value);
        bool TryGetString(uint id, uint property, out string value);
        /// <summary>The server's order of a container's items (or, with <paramref name="packs"/>, its packs).</summary>
        bool TryGetOrder(uint container, bool packs, out uint[] ids);
        string ServerName { get; }
        bool Use(uint id);
        bool Wield(uint id, uint equipMask);
        bool Move(uint id, uint container, int slot, int amount);
        bool Split(uint id, uint container, int slot, int amount);
        bool Drop(uint id);
        bool Give(uint id, uint target, int amount);
        bool Identify(uint id);
        (int Seq, uint Error) LastUseDone { get; }
        (int Seq, uint Error, uint EventType, uint ObjectId) LastWeenieError { get; }
    }

    public static partial class FacesHost
    {
        /// <summary>The player's items and the item actions, from the host; null: none known.</summary>
        public static IClientItems? Items { get; set; }
    }
}

namespace RynthCore.Engine.Compatibility
{
    internal static partial class ClientObjectHooks
    {
        internal static bool TryReadItemFields(uint objectId, out ItemPwdFields f)
        {
            f = default;
            if (FacesHost.Items?.TryReadItem(objectId, out ItemFacts i) != true) return false;
            f = new ItemPwdFields
            {
                Wcid = i.Wcid, Icon = i.Icon, Container = i.Container, Wielder = i.Wielder, ValidLocations = i.ValidLocations,
                Location = i.Location, Type = i.Type, Value = i.Value, Useability = i.Useability, StackSize = i.StackSize,
                MaxStackSize = i.MaxStackSize, Bitfield = i.Bitfield, SpellId = i.SpellId, ItemsCapacity = i.ItemsCapacity,
                Burden = i.Burden, MaterialType = i.MaterialType, Structure = i.Structure, MaxStructure = i.MaxStructure,
                Workmanship = i.Workmanship,
            };
            return true;
        }

        internal static int CollectOwnedIdsFromSnapshot(uint containerId, Span<uint> dest) =>
            FacesHost.Items?.OwnedIds(containerId, dest) ?? 0;

        public static bool TryGetObjectOwnershipInfo(uint objectId, out uint containerID, out uint wielderID, out uint location)
        {
            containerID = wielderID = location = 0;
            return FacesHost.Items?.TryGetOwnership(objectId, out containerID, out wielderID, out location) ?? false;
        }

        public static bool TryGetObjectAttribute(uint objectId, uint stype, int raw, out uint value)
        {
            value = 0;
            return FacesHost.Items?.TryGetAttribute(objectId, stype, raw != 0, out value) ?? false;
        }
    }

    internal static partial class ClientHelperHooks
    {
        public static bool HasGiveObjectTo => FacesHost.Items != null;
        public static bool HasPutItemInContainer => FacesHost.Items != null;
        public static bool HasWieldItem => FacesHost.Items != null;
        public static bool HasDropItem => FacesHost.Items != null;
        public static bool HasGetPlayerId => FacesHost.Objects != null;

        public static bool UseObject(uint objectId) => FacesHost.Items?.Use(objectId) ?? false;
        public static bool MoveItemInternal(uint objectId, uint targetContainerId, int slot, int amount) =>
            FacesHost.Items?.Move(objectId, targetContainerId, slot, amount) ?? false;
        public static bool SplitStackInternal(uint objectId, uint targetContainerId, int slot, int amount) =>
            FacesHost.Items?.Split(objectId, targetContainerId, slot, amount) ?? false;
        public static bool PutItemInContainerAt(uint objectId, uint containerId, int slot) =>
            FacesHost.Items?.Move(objectId, containerId, slot, 0) ?? false;
        public static bool GiveObjectTo(uint objectId, uint targetId, int amount = 0) =>
            FacesHost.Items?.Give(objectId, targetId, amount) ?? false;
        public static bool WieldItem(uint objectId, uint equipMask) => FacesHost.Items?.Wield(objectId, equipMask) ?? false;
        public static bool DropItem(uint objectId) => FacesHost.Items?.Drop(objectId) ?? false;
        internal static bool IsOwnedContainerFull(uint target) => FacesHost.Items?.IsContainerFull(target) ?? false;

        /// <summary>The retail split box isn't here.</summary>
        public static bool TryReadSplitAmount(out int amount)
        {
            amount = 0;
            return false;
        }
    }

    internal static partial class ClientActionHooks
    {
        public static bool RequestId(uint objectId) => FacesHost.Items?.Identify(objectId) ?? false;
    }

    internal static partial class AppraisalHooks
    {
        public static bool HasAppraisalData(uint objectId) => FacesHost.Items?.HasAppraisal(objectId) ?? false;
        public static int GetObjectSpellIds(uint guid, uint[] output, int maxCount)
        {
            if (FacesHost.Items == null || maxCount <= 0) return -1;
            var into = new uint[Math.Min(maxCount, output.Length)];
            int n = FacesHost.Items.SpellIds(guid, into);
            if (n > 0) Array.Copy(into, output, Math.Min(n, into.Length));
            return n;
        }
        public static bool TryGetCachedIntProperty(uint objectId, uint stype, out int value)
        {
            value = 0;
            return FacesHost.Objects?.TryGetInt(objectId, stype, out value) ?? false;
        }
        public static bool TryGetCachedBoolProperty(uint objectId, uint stype, out bool value)
        {
            value = false;
            return FacesHost.Items?.TryGetBool(objectId, stype, out value) ?? false;
        }
        public static bool TryGetCachedDoubleProperty(uint objectId, uint stype, out double value)
        {
            value = 0;
            return FacesHost.Items?.TryGetDouble(objectId, stype, out value) ?? false;
        }
    }

    internal static partial class SmartBoxHooks
    {
        public static int GetUseDoneSeq() => FacesHost.Items?.LastUseDone.Seq ?? 0;
        public static bool TryGetLastUseDone(out int seq, out uint error)
        {
            (seq, error) = FacesHost.Items?.LastUseDone ?? (0, 0u);
            return FacesHost.Items != null;
        }
        public static bool TryGetLastWeenieError(out int seq, out uint error, out uint eventType, out uint objectId)
        {
            (seq, error, eventType, objectId) = FacesHost.Items?.LastWeenieError ?? (0, 0u, 0u, 0u);
            return FacesHost.Items != null;
        }
    }

    /// <summary>The client's own item-action gates: the host has none to wait on.</summary>
    internal static partial class ClientActionGates
    {
        public static bool IsRequestGateAvailable => false;
        public static string RequestTypeName(uint type) => "";
        public static bool TryReadAttacking(out bool attacking) { attacking = false; return false; }
        public static bool TryReadPending(out uint type, out uint objectId, out double since) { type = objectId = 0; since = 0; return false; }
    }

    internal static partial class AcMainThreadQueue
    {
        public static bool EnqueueSetSelectedObject(uint objectId) => EnqueueOverlaySelect(objectId);
    }

    internal static partial class SessionStateRegistry
    {
        internal static string LastServerName => FacesHost.Items?.ServerName ?? string.Empty;
    }


    internal static partial class DragDropHooks
    {
        public static bool IsInstalled => false;
    }

    internal static partial class LootWindowSettings
    {
        /// <summary>The loot window isn't here: the switches are kept for the settings rows, and change nothing.</summary>
        public static bool Enabled { get; set; }
        public static bool HideRetail { get; set; }
    }

    /// <summary>One community server's Vault: not here.</summary>
    internal static partial class VaultFeed
    {
        public static bool Unsupported => true;
        public static bool Available => false;
        public static bool Awaiting => false;
        public static string Status => "";
        public static VaultSnapshot? Snapshot => null;
        public static void RequestRefresh() { }
        public static void ViewOpened() { }
    }

}

namespace RynthCore.Engine.Net
{
    internal static partial class InventoryOrder
    {
        private static int _version, _lastHash;

        /// <summary>Changes whenever the player's lists changed.</summary>
        public static int Version
        {
            get
            {
                uint me = FacesHost.Objects?.PlayerId ?? 0;
                int hash = unchecked((int)(ListHash(me, false) * 31 + ListHash(me, true)));
                if (hash != _lastHash) { _lastHash = hash; _version++; }
                return _version;
            }
        }

        public static bool TryGetOrder(uint container, bool slotKind, out uint[] ids)
        {
            ids = Array.Empty<uint>();
            return FacesHost.Items?.TryGetOrder(container, slotKind, out ids) ?? false;
        }

        /// <summary>FNV-1a over a list's ids; 0 when it isn't known.</summary>
        public static uint ListHash(uint container, bool slotKind)
        {
            if (!TryGetOrder(container, slotKind, out uint[] ids)) return 0;
            uint h = 2166136261;
            foreach (uint id in ids) { h ^= id; h *= 16777619; }
            return h;
        }

        /// <summary>As the engine: the items in the column's order when it names each of them. Pure.</summary>
        public static bool SortByColumn<T>(T[] items, int start, Func<T, uint> idOf, IReadOnlyList<uint> column)
        {
            if (start < 0 || start > items.Length) return false;
            var rank = new Dictionary<uint, int>(column.Count);
            for (int i = 0; i < column.Count; i++) rank.TryAdd(column[i], i);
            for (int i = start; i < items.Length; i++)
                if (!rank.ContainsKey(idOf(items[i]))) return false;
            Array.Sort(items, start, items.Length - start, Comparer<T>.Create((a, b) => rank[idOf(a)].CompareTo(rank[idOf(b)])));
            return true;
        }
    }

    internal static partial class EngineSendMarker
    {
        [ThreadStatic] private static IdRequester t_current;

        public static Scope Enter(IdRequester who)
        {
            IdRequester previous = t_current;
            t_current = who;
            return new Scope(previous);
        }
    }
}

namespace RynthCore.Engine.ImGuiBackend
{
    internal static partial class ImGuiPanelHost
    {
        /// <summary>The face under the pointer: the faces here aren't asked.</summary>
        public static string? HoveredTitle => null;
    }
}

namespace RynthCore.Engine.ImGuiBackend.Panels
{
    /// <summary>The loot window isn't here: the inventory's drops onto it have nothing to land on.</summary>
    internal static partial class LootDropTargets
    {
        public static uint Dragging;
        public static void BeginFrame() { }
        public static void Add(Vector2 min, Vector2 max, uint container, string label) { }
    }

    internal sealed partial class LootWindowFace
    {
        public const string Title = "Loot";
        public const string EnableTip = "The loot window isn't here.";
        public const string HideTip = "The loot window isn't here.";
    }

    internal sealed partial class MiniRemoteFace
    {
        public const string Title = "Mini Remote";
    }
}

namespace RynthCore.Engine.D3D9
{
    internal static partial class VideoPatchPolicy
    {
        /// <summary>A character's key: server and name.</summary>
        public static string CharacterKey(string? server, string? character) => $"{server}|{character}";
    }
}
