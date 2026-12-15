// The client's object table and selection as the faces ask for them (the engine reads them from the game
// client's memory), answered by the host from its own world model through FacesHost.Objects.

using System;

namespace RynthCore.Faces
{
    /// <summary>What the faces ask of the client's objects and its selection.</summary>
    public interface IClientObjects
    {
        /// <summary>The object the player has selected; 0 for none.</summary>
        uint SelectedId { get; }
        /// <summary>The player's own object; 0 before login.</summary>
        uint PlayerId { get; }
        /// <summary>Every object the client knows now.</summary>
        uint[] LiveIds { get; }
        /// <summary>Where the object is: its cell and the position in its landblock.</summary>
        bool TryGetPosition(uint id, out uint cell, out float x, out float y, out float z);
        /// <summary>Asks to select the object (a click on it in a face); false when it can't be asked now.</summary>
        bool Select(uint id);
        /// <summary>The player's character's name; empty before login.</summary>
        string CharacterName { get; }
        /// <summary>The player has entered the world (login complete).</summary>
        bool InWorld { get; }
        /// <summary>The player left the world after being in it (a logout seen).</summary>
        bool LoggedOut { get; }
        /// <summary>The player is in portal space.</summary>
        bool Portaling { get; }
        /// <summary>The player's compass heading: 0 north, clockwise, degrees.</summary>
        bool TryGetCompass(out float heading);
        /// <summary>The player's vitals: current and buffed maximum, as the client's bars.</summary>
        bool TryGetVitals(out uint health, out uint maxHealth, out uint stamina, out uint maxStamina, out uint mana, out uint maxMana);
        /// <summary>The server's time now (seconds); 0 before the first time sync.</summary>
        double ServerTime { get; }
        /// <summary>
        /// The player's enchantments with their stat mods: spell id, expiry (server seconds), mod type, key and
        /// value, spell category; up to the arrays' length. The count, or -1 when none are known.
        /// </summary>
        int CopyPlayerStatMods(uint[] spellIds, double[] expiryTimes, uint[] modTypes, uint[] modKeys, float[] modVals, uint[] categories);
        bool TryGetName(uint id, out string name);
        bool TryGetWcid(uint id, out uint wcid);
        /// <summary>The object's ITEM_TYPE flags.</summary>
        bool TryGetItemType(uint id, out uint itemType);
        /// <summary>The object description's flags (BF_PLAYER 0x8, BF_ATTACKABLE 0x10, …), its container and wielder.</summary>
        bool TryGetDescription(uint id, out uint flags, out uint containerId, out uint wielderId);
        /// <summary>Whether the player could attack it, as the client decides.</summary>
        bool TryGetAttackable(uint id, out bool attackable);
        /// <summary>An instance-id property of the object (PetOwner 44, Monarch 26, …).</summary>
        bool TryGetInstanceId(uint id, uint property, out uint value);
        /// <summary>An int property of the object (the player's level, 25, …).</summary>
        bool TryGetInt(uint id, uint property, out int value);
        /// <summary>A data-id property of the object.</summary>
        bool TryGetDataId(uint id, uint property, out uint value);
        /// <summary>The player's progress (skills, attributes, vitals, experience, buffs); null before it is known.</summary>
        ProgressFacts? Progress();
    }

    public static partial class FacesHost
    {
        /// <summary>The client's objects and selection, from the host; null: none known.</summary>
        public static IClientObjects? Objects { get; set; }

        /// <summary>A face asked to select this object while drawing; the next <see cref="Step"/> asks the host.</summary>
        internal static uint PendingSelect;
    }
}

namespace RynthCore.Engine.Compatibility
{
    using RynthCore.Faces;

    internal static partial class ClientObjectHooks
    {
        public static bool TryGetObjectName(uint objectId, out string name)
        {
            name = "";
            return FacesHost.Objects?.TryGetName(objectId, out name) ?? false;
        }

        public static bool TryGetSnapshotName(uint objectId, out string name)
        {
            name = "";
            return FacesHost.Objects?.TryGetName(objectId, out name) ?? false;
        }

        public static bool TryGetObjectWcid(uint objectId, out uint wcid)
        {
            wcid = 0;
            return FacesHost.Objects?.TryGetWcid(objectId, out wcid) ?? false;
        }

        public static bool TryGetSnapshotItemType(uint objectId, out uint typeFlags)
        {
            typeFlags = 0;
            return FacesHost.Objects?.TryGetItemType(objectId, out typeFlags) ?? false;
        }

        public static bool TryGetSnapshotPwdInfo(uint objectId, out uint bitfield, out uint containerId, out uint wielderId)
        {
            bitfield = containerId = wielderId = 0;
            return FacesHost.Objects?.TryGetDescription(objectId, out bitfield, out containerId, out wielderId) ?? false;
        }

        public static bool TryGetSnapshotAttackable(uint objectId, out bool attackable)
        {
            attackable = false;
            return FacesHost.Objects?.TryGetAttackable(objectId, out attackable) ?? false;
        }

        public static uint[] LiveObjectIds => FacesHost.Objects?.LiveIds ?? Array.Empty<uint>();

        public static bool TryGetSnapshotPosition(uint objectId, out uint objCellId, out float x, out float y, out float z)
        {
            objCellId = 0;
            x = y = z = 0;
            return FacesHost.Objects?.TryGetPosition(objectId, out objCellId, out x, out y, out z) ?? false;
        }

        public static bool TryGetObjectInstanceIdProperty(uint objectId, uint stype, out uint value)
        {
            value = 0;
            return objectId != 0 && (FacesHost.Objects?.TryGetInstanceId(objectId, stype, out value) ?? false);
        }
    }

    internal static partial class ClientHelperHooks
    {
        public static uint GetSelectedItemId() => FacesHost.Objects?.SelectedId ?? 0;

        public static uint GetPlayerId() => FacesHost.Objects?.PlayerId ?? 0;
    }

    internal static partial class LoginLifecycleHooks
    {
        public static bool HasObservedLoginComplete => FacesHost.Objects?.InWorld ?? false;
    }

    internal static partial class LogoutLifecycleHooks
    {
        public static bool HasObservedLogout => FacesHost.Objects?.LoggedOut ?? false;
    }

    internal static partial class TeleportStateHooks
    {
        public static bool IsPortaling => FacesHost.Objects?.Portaling ?? false;
    }

    internal static partial class PlayerVitalsHooks
    {
        public static bool TryGetSnapshot(out PlayerVitalsSnapshot snapshot)
        {
            snapshot = default;
            if (FacesHost.Objects?.TryGetVitals(out uint h, out uint mh, out uint s, out uint ms, out uint m, out uint mm) != true)
                return false;
            snapshot = new PlayerVitalsSnapshot(h, mh, s, ms, m, mm);
            return true;
        }
    }

    internal static partial class TimeSyncHooks
    {
        public static double GetCurrentServerTime() => FacesHost.Objects?.ServerTime ?? 0;
    }

    internal static partial class EnchantmentHooks
    {
        internal static int CopyPlayerStatMods(uint[] spellIds, double[] expiryTimes, uint[] modTypes, uint[] modKeys,
            float[] modVals, uint[] categories) =>
            FacesHost.Objects?.CopyPlayerStatMods(spellIds, expiryTimes, modTypes, modKeys, modVals, categories) ?? -1;
    }

    internal static partial class SelectedTargetHooks
    {
        public static bool IsInstalled => FacesHost.Objects != null;

        public static uint ReadCurrentSelectedId() => FacesHost.Objects?.SelectedId ?? 0;
    }

    internal static partial class AcMainThreadQueue
    {
        /// <summary>A face's click selects the object: asked of the host at the next step, as the engine
        /// applies it on the client's thread.</summary>
        public static bool EnqueueOverlaySelect(uint objectId)
        {
            if (objectId == 0 || FacesHost.Objects == null) return false;
            FacesHost.PendingSelect = objectId;
            return true;
        }

        /// <summary>A face's line in the chat window (Sense's alert, a setting's note), in the chat colour given.</summary>
        public static bool EnqueueWriteToChat(string text, int color)
        {
            if (FacesHost.Print is not { } print || string.IsNullOrEmpty(text)) return false;
            print(text, color);
            return true;
        }
    }
}
