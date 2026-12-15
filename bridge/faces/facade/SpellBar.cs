// The Spell Bar face's view of the game: the player's spell bars as the host tells them (the engine reads the
// client's own favourites), a click's cast through the host's cast slot (the engine's cast queue), and whether a
// cast is under way. The client's own spell bar isn't the faces' to read or hide here: no tab of it is known open,
// and the Spell Bar shows the tab the player picks.

using System;

namespace RynthCore.Faces
{
    /// <summary>What the Spell Bar asks of the host: the player's spell bars, and casting from them.</summary>
    public interface ISpellCasting
    {
        /// <summary>The eight spell bars, each its spell ids in bar order; null until the host has told them.</summary>
        uint[][]? SpellBars { get; }

        /// <summary>A face shows the spell bars: the host is asked for them while it does.</summary>
        void WantSpellBars();

        /// <summary>
        /// Cast <paramref name="spell"/> as the engine's cast queue does (target 0: as the client's own spell bar, on
        /// the player for a spell cast on oneself, else on the selected target); false when it can't be queued now.
        /// </summary>
        bool Cast(uint target, uint spell);

        /// <summary>1 while a cast is under way (the engine's cast gate), else 0.</summary>
        int CastBusy { get; }
    }

    public static partial class FacesHost
    {
        /// <summary>The player's spell bars and casting, from the host; null: none.</summary>
        public static ISpellCasting? Casting { get; set; }
    }
}

namespace RynthCore.Engine.Compatibility
{
    internal static partial class AcSpellFavorites
    {
        public static uint[][]? Tabs => global::RynthCore.Faces.FacesHost.Casting?.SpellBars;

        public static void Want() => global::RynthCore.Faces.FacesHost.Casting?.WantSpellBars();
    }

    internal static partial class AcMainThreadQueue
    {
        public static bool EnqueueCast(uint targetId, uint spellId) =>
            global::RynthCore.Faces.FacesHost.Casting?.Cast(targetId, spellId) ?? false;
    }

    internal static partial class CastGate
    {
        public static int GetCastBusyState() => global::RynthCore.Faces.FacesHost.Casting?.CastBusy ?? 0;
    }

    internal static partial class RetailSpellbarHooks
    {
        /// <summary>The client's own spell bar's open tab isn't known here.</summary>
        public static int AcOpenTab => -1;

        public static bool AcTabRequestPending => false;

        /// <summary>The client's own spell bar is never hidden here, so there is nothing to show for editing.</summary>
        public static bool HideRetailSpellbar { get => false; set { } }

        public static bool EditingInAcBar { get => false; set { } }

        public static void WantAcTab() { }

        public static void RequestAcTab(int tab) { }
    }
}
