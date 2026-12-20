// The engine's panels the bridge hosts beside the faces it had: Sense (the watch list over every object the client
// knows), the Spell Bar (the player's spell bars, a click casting through the plugins' cast slot), Chat's filters and
// Monster Detail by their own names, and a plugin's own window (RynthVision's Vision, RynthNet's Characters) through
// RynthCore's /rc ui, as the engine's panels include them.

using RemotePlugin.Sdk;
using RynthCore.Faces;
using RynthCore.Headless.Host;
using Xunit;

namespace RynthSidecar.Tests;

public partial class WindowsTests
{
    private static List<(string Text, bool Ok)> Rc(string line)
    {
        var said = new List<(string, bool)>();
        Assert.True(FacesHost.HandleCommand(line, (t, ok) => said.Add((t, ok))));
        return said;
    }

    /// <summary>
    /// Sense finds every object the client knows whose name is on its list (here the mosswart of the login), and
    /// opens and closes by /rc sense and /rc ui, as the engine's panel does.
    /// </summary>
    [Fact]
    public void Sense_finds_the_objects_its_list_names_and_opens_by_its_commands()
    {
        string folder = Path.Combine(FacesRig.DataDir.Value, "RynthCore");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "sense.txt"), "term=1|Mosswart\n");
        using var rig = new FacesRig("Sense");
        var source = typeof(FacesHost).Assembly.GetType("RynthCore.Engine.UI.Data.UiSources")!.GetField("Sense")!.GetValue(null)!;
        string[] Rows()
        {
            object? snap = source.GetType().GetProperty("Current")!.GetValue(source);
            if (snap?.GetType().GetProperty("Value")!.GetValue(snap) is not { } view) return Array.Empty<string>();
            var rows = (Array)view.GetType().GetProperty("Rows")!.GetValue(view)!;
            return rows.Cast<object>().Select(r => (string)r.GetType().GetField("Name")!.GetValue(r)!).ToArray();
        }
        Assert.True(SpinWait.SpinUntil(() =>
        {
            FacesRig.RefreshSources();
            rig.Frames(2);
            return Rows().Contains("Mudlurk Mosswart");
        }, TimeSpan.FromSeconds(30)), "Sense never listed the mosswart: " + string.Join(", ", Rows()));
        Assert.Equal(4, rig.Rect("Sense").Length);
        Assert.DoesNotContain(rig.LoggedNow(), l => l.StartsWith("[faces] Sense"));

        Assert.Equal(("Sense closed.", true), Rc("/rc sense").Single());
        Assert.False(FacesHost.IsOpen("Sense"));
        Assert.Equal(("Sense opened.", true), Rc("/rc ui open Sense").Single());
        Assert.True(FacesHost.IsOpen("Sense"));
    }

    /// <summary>The Spell Bar's view of the host, played by the test.</summary>
    private sealed class FakeCasting : ISpellCasting
    {
        public uint[][]? SpellBars { get; set; }
        public int Wanted;
        public readonly List<(uint Target, uint Spell)> Casts = new();
        public void WantSpellBars() => Wanted++;
        public bool Cast(uint target, uint spell)
        {
            Casts.Add((target, spell));
            return true;
        }
        public int CastBusy => 0;
    }

    /// <summary>
    /// The Spell Bar shows the player's spell bars as the host tells them, and a click on a spell casts it as the
    /// client's own spell bar does (target 0); /rc spellbar opens, closes and describes it.
    /// </summary>
    [Fact]
    public void The_spell_bar_shows_the_players_spell_bars_and_a_click_casts_the_spell()
    {
        var casting = new FakeCasting { SpellBars = new[] { new uint[] { 1349, 2 }, Array.Empty<uint>(), Array.Empty<uint>(),
            Array.Empty<uint>(), Array.Empty<uint>(), Array.Empty<uint>(), Array.Empty<uint>(), Array.Empty<uint>() } };
        using var rig = new FacesRig("SpellBar");
        FacesHost.Casting = casting;
        rig.Frames(3);
        Assert.True(casting.Wanted > 0);
        float[] rect = rig.Rect("Spell Bar");
        // Below the tab strip (a click on a tab shows that tab, here empty).
        Assert.True(rig.Sweep(rect, 46, rect[3] - 4, 6, () => casting.Casts.Count > 0), string.Join("\n", rig.LoggedNow().TakeLast(10)));
        Assert.Contains(casting.Casts[0], new[] { (0u, 1349u), (0u, 2u) });
        Assert.DoesNotContain(rig.LoggedNow(), l => l.StartsWith("[faces] Spell Bar"));

        Assert.Contains("Spell bar window is open.", Rc("/rc spellbar status").Single().Text);
        Assert.Equal(("Spell Bar closed.", true), Rc("/rc spellbar hide").Single());
        Assert.Equal(("Spell Bar opened.", true), Rc("/rc spellbar").Single());
    }

    /// <summary>
    /// The host's spell bars as player.get's spell_bars gives them, asked for each second only while a face shows them;
    /// a cast from the bar goes to the plugins' cast slot, one at a time.
    /// </summary>
    [Fact]
    public void The_host_is_asked_for_the_spell_bars_only_while_shown_and_a_cast_takes_the_cast_slot()
    {
        Assert.Equal(new[] { new uint[] { 1349, 2 }, Array.Empty<uint>() },
            SpellCasting.ReadBars(PluginValue.List(PluginValue.List(PluginValue.From(1349L), PluginValue.From(2L)), PluginValue.EmptyList)));
        Assert.Null(SpellCasting.ReadBars(PluginValue.Null));

        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        BridgeTable.Host(ctx, fx.Fed, out HostSlots slots);
        long now = 0;
        var asked = new List<string>();
        var casting = new SpellCasting((op, args, then) =>
        {
            asked.Add($"{op} {args.GetString("field")}");
            then(CallResult.Ok(PluginValue.List(PluginValue.List(PluginValue.From(1349L)))));
        }, ctx, slots, () => now);
        casting.OnFrame();
        Assert.Empty(asked);
        casting.WantSpellBars();
        casting.OnFrame();
        Assert.Equal(new[] { "player.get spell_bars" }, asked);
        Assert.Equal(1349u, casting.SpellBars![0].Single());
        now += 500;
        casting.OnFrame();
        Assert.Single(asked);
        now += 600;
        casting.OnFrame();
        Assert.Equal(2, asked.Count);
        now += 3_000;
        casting.OnFrame();
        Assert.Equal(2, asked.Count);

        Assert.True(casting.Cast(0, 1349));
        Assert.True(slots.CastPending);
        Assert.False(casting.Cast(0, 2));
    }

    /// <summary>
    /// Chat's filters and Monster Detail open by their own names, and a plugin's own window (its manifest's: here the
    /// stand-in's "Drawer Bar", as RynthVision's Vision) opens, closes and is listed through /rc ui.
    /// </summary>
    [Fact]
    public void Chat_filters_monster_detail_and_a_plugins_own_window_open_by_rc_ui()
    {
        using (var rig = new FacesRig("Chat", "Damage"))
        {
            rig.Frames(2);
            Assert.Equal(("ChatFilters opened.", true), Rc("/rc ui open ChatFilters").Single());
            Assert.True(FacesHost.IsOpen("ChatFilters"));
            Assert.Equal(("Monster Detail opened.", true), Rc("/rc ui open Monster Detail").Single());
            Assert.True(FacesHost.IsOpen("Monster Detail"));
        }
        using (var rig = new FacesRig("drawer.dll", new[] { "Tracker" }))
        {
            rig.Frames(3);
            Assert.False(rig.Windows.HostedWindows.Single(w => w.Title == "Drawer Bar").Open);
            Assert.Equal(("Drawer Bar opened.", true), Rc("/rc ui open Drawer Bar").Single());
            Assert.True(rig.Windows.HostedWindows.Single(w => w.Title == "Drawer Bar").Open);
            Assert.Contains("Drawer Bar (open)", Rc("/rc ui list").Single().Text);
            Assert.Equal(("Drawer Bar closed.", true), Rc("/rc ui toggle Drawer Bar").Single());
            Assert.False(Rc("/rc ui open Nothing Here").Single().Ok);
        }
    }
}
