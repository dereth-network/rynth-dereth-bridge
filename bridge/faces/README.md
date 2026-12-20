# RynthCore's engine-drawn faces in the sidecar

RynthCore's own face code, compiled unchanged against a facade of ours, drawn through the ImGui bridge as
the host's windows of the plugin's own drawing. The faces so far, by the name the config gives them: `Meta` (the meta editor), `Nav` (the
route editor), `LootEditor` (the loot profile editor), `Damage` (the damage panel, which opens Monster
Detail on a monster), `Items` (weapons, consumables, mana tapping), `ItemTool` (the chest looter and quick
give), `Lua` (RynthLua's scripts, editor and console), `Tracker` (RynthTracker's session numbers),
`Settings` (RynthAi's settings; the game client's own tabs are left out), `Radar` (a click on a dot selects
it), `DungeonMap` (the dungeon's floors and walls from RynthAi's radar snapshot), `Classic` (the RynthAi
dashboard's retail look, in a window of its own), `RynthNav` (RynthNav's panel; its arrow opens when
RynthNav asks), `WorldMap` and `MiniMap` (the map picture is RynthNav's `NavData`, under the RynthCore install
folder), `Chat` (RynthChat's window), `Skills` (skills, attributes and vitals from the host's character
sheet; its raise and train buttons spend through the host, as the plugins' Raise and TrainSkill do) and
`Inventory` (the player's packs from the host's world model, in the engine's modern or retail look; its use,
wield, move, split, drop, give and identify are the host's own action requests), `Sense` (the watch list: every
object the host knows whose name is on it) and `SpellBar` (the player's eight spell bars as the host tells them; a
click casts through the plugins' cast slot, as the client's own bar casts, and the client's own bar is never read
or hidden). Chat's filters and Monster Detail open by their own names too. Upstream retired its Monsters face; its
work is in those two. The Vision panel is RynthVision's own window (its manifest's), which `/rc ui` reaches by its
title, as it does any plugin's window (RynthNet's Characters too).

## Using it

- **Build:** `bridge/build.ps1` runs `faces/generator/run.sh` before it builds the sidecar (with `--check` when it
  builds the pinned release). To run the generator alone after `bridge/patches/apply.sh`:
  `bridge/faces/generator/run.sh`. It needs only `dotnet`, on any OS.
- **Switch it on:** the sidecar's config, with `"draw": true`, names the faces that open at the start, by each
  face's class name less "Face": `"faces": ["Radar", "Tracker"]`. The bridge opens none at the start.
  Any face named turns them all on: the rest open by command. Each opens in a window of its own, where the engine
  would first put it (a script window's own spot, its corner, the middle), else at (40, 40), 30 further down and
  right for each other face open; and every window, the plugins' own too, is kept on the screen (pulled in when it
  doesn't fit, back to its place when it does). What a face's registration adds beside it (the RynthNav arrow,
  Monster Detail beside Damage) opens when asked.
- **Open and close them:** with the faces on, RynthCore's own `/rc` commands work as in the engine, typed by
  the player or invoked by a plugin: `/rc ui list`, `/rc ui open|close|toggle <panel>` (or `/rc panels`; a plugin's
  own window by its title too), `/rc settings [tab]`, `/rc itemtool`, `/rc inventory`, `/rc itemcount`, `/rc sense`,
  `/rc spellbar [show|hide|toggle|status]`, `/rc characters`, `/rc skills [show|hide|toggle]`,
  `/rc dashboard classic|modern|tab <tab>` (the Classic window follows the
  dashboard's look, kept across sessions). Other `/rc` verbs are the engine's: they answer that they aren't
  available here, and never reach the server as chat (the sidecar answers RynthCore's host's EngineCommand
  for them).
- **Through the plugin contract** (`faces/facade/Contract.cs`, answered by `bridge/sidecar/HostContract.cs`
  over the mirror link, on a host with API 0.9):
  - **the vendor:** the Inventory's "Buy how many?" box reads the open vendor from `vendor.info` (its rates,
    its currency, what the character can pay) and buys through `vendor.buy`;
  - **the game's own pages:** the engine's panel numbers (`AcPanels`) open and close the host's pages
    (`retail_ui.open`, `close`; `retail_ui.pages` says which there are);
  - **raising and training:** the Skills face's raise buttons ("+1", +10, +100, Max) and its Train go through the
    sidecar's trainer (`bridge/sidecar/Trainer.cs`) by the same checks as the plugins' Raise and TrainSkill: the
    ranks the face's price buys, at exactly that price, one raise at a time; at most 100 at once, so a bigger one
    (Max, from low ranks) raises 100 and the next click raises more; each rank is a
    `character.raise_attribute`, `raise_vital` or `raise_skill` in turn, a train is `character.train_skill`. The
    host prices them from the same dats the faces read (the config's `acFolder`, else beside the sidecar). The
    click on the face is the player's gesture behind it (any press, key or text on the sidecar's windows is one, for
    30 s); without one the face says the raise couldn't be sent;
  - **drags:** what the player carries in the host's windows is the frame fact `drag` (the faces'
    `CurrentDragObject`), and an object let go over the faces' windows (`ui.dropped`) reaches the face whose
    drop target is there, as a drop from the client's own windows does in the engine. While it's carried
    it is also RynthCore's item drag in ImGui, so a plugin's own drop targets (RynthAi's Mini Remote slots)
    take it when it's let go over them, and never on hover or when it's given up elsewhere. A face's own drag
    out of the sidecar's windows isn't carried to the host (the engine doesn't either).
- **A plugin's buttons open them too:** the plugin API's SetPanelOpen (the sidecar's entry in the plugins' table,
  `bridge/sidecar/BridgeTable.cs`) opens, closes, toggles or asks about a face by its title or name, as RynthAi's
  dashboard does for Settings, Monsters (the Damage panel it was retired into), Nav, the Loot Editor, Meta, the
  maps, Lua, Items, the Inventory and Item Count. The change lands on the next frame. A key with no face here
  (another plugin's window, the engine's Mini Remote) answers "no such panel" and is logged once
  (`[faces] a plugin asked for the panel "…", which isn't here`).
- **RynthChat's window** is a second chat beside the host's own, which stays: it shows RynthChat's lines, and
  its input line takes the keyboard when clicked. While it has it, the host's key, text and paste events go to
  the line instead of ImGui; a line sent goes through RynthChat to the host's chat parser (so `/rc` works
  there too). Its clipboard is the host's (a copy is sent to the host; a paste is what the player pasted). The
  Discord relay isn't in the sidecar.
- **Fonts:** the faces use Segoe UI and Consolas, which are Windows's own. Elsewhere, point
  `RYNTH_FONTS_DIR` at a folder holding substitutes under those file names (`segoeui.ttf`, `segoeuib.ttf`,
  `consola.ttf`); the tests copy the engine's embedded Barlow there. On Windows, leave it unset.
- **RynthAi's dashboard drawers:** with the faces on, RynthAi's own dashboard (a `windows` surface) gets the
  bodies of its three drawers that show Settings rows (ranges, patrol, pinned) from the faces, through the
  plugin API's RenderSettingsDrawer (the sidecar's entry in the plugins' table).
- **The Mini Remote** is not a face here: RynthAi draws it whole (toggles, tabs) as its surface
  `miniremote-window`, which the sidecar's `windows` draws in a window of its own, sized as RynthAi asks
  (`"RynthAi miniremote-window 460 40"`). The engine's own Mini Remote face adds only a rail of engine sections,
  and isn't here.
- **Icons for the plugins:** with the faces on, a plugin's own drawing gets its icons, objects, spells and
  retail pictures from portal.dat as textures (plugin API GetIconTexture, as the engine answers it;
  the sidecar's entry in the plugins' table), so RynthAi's windows show their item icons. The
  first one made in a session is logged (`[faces] icons: …`).
- **Retail pictures:** the Classic look draws the client's own pictures from `client_portal.dat`, looked for
  in `RYNTH_FACES_AC_DIR` when it is set (the sidecar sets it to its dats: the config's `acFolder`, else beside
  the sidecar, where the bridge links them), then beside the sidecar. They
  reach the host as textures (RGBA; the world map's DXT1 tiles are decoded first). Without the dat, the faces
  draw their own stand-ins.
- **Settings files:** the faces keep their own (column widths, text size, theme, the tracker's rows) under
  `RYNTH_FACES_DATA_DIR`. The sidecar sets it to its config's `facesData` folder (by default `faces-data`
  beside the config), so a player's RynthCore settings are never touched; a value already in the environment
  wins. Unset (the faces outside the sidecar), they are where RynthCore keeps them (`%LOCALAPPDATA%\RynthCore`
  and `%APPDATA%\RynthCore`). The tests set it to a temporary folder. One file is shared with the plugins instead:
  the dashboard's state, whose look (Classic or Modern) RynthAi reads, goes in the AppData the plugins see
  (`RYNTH_PLUGIN_PROFILE_DIR`'s, which the bridge sets). RynthAi steps its own dashboard aside for the Classic look
  only inside the game client (since 2026.12.19.2); here the sidecar doesn't draw RynthAi's dashboard window while the
  look is Classic, as rynth-host stands its own copy of the face in.
- **RynthCore's own cimgui:** the bridge uses the player's install's `RynthCore.cimgui.dll`, and `RYNTH_CIMGUI`
  can name one. With it, a
  failed ImGui assert is logged (`[imgui] assert failed: ...`) and drawing goes on, as in the engine, and the
  meta and Lua editors have their source view. Without it the sidecar draws with ImGui.NET's, whose asserts end
  the process (on Windows they wait on a dialog nobody sees): the faces' known ones are rewritten
  (`FacesImGui`).
- **What isn't there:** with ImGui.NET's cimgui, the meta editor's Source view and the Lua editor (the native
  text editor RynthCore's own build carries) show their fallback message. Pop-out windows aren't there. The loot editor's external editor (the Avalonia one) is not here: its button logs it as
  not available (off Windows the button's thread setup throws first, and the face recovers). Nothing is
  dragged in from the client's own windows, so its drop target never takes an item. The Inventory has no
  vendor buy box, Vault, loot window or retail split box, and doesn't open or cover the client's own windows;
  the host keeps only the player's own pack order, so an opened side pack is in the model's own order.

## What is in this folder

| Path | What |
|---|---|
| `faces.toml` | the manifest: the folders carried, the files cut at, the types carved or copied whole, the rewrites, the faces and their seed files |
| `carried.txt` | the files carried from RynthCore: path, lines, a hash prefix of upstream's file, and "rewritten" where a rewrite applies to the copy |
| `boundary.txt` | what the carried code uses across the cut, and what answers it: `hand` (`facade/`), `stub` (generated, "not available", logged once), `copy` (a declaration copied whole) or `carve` (a member copied) |
| `facade/` | our facade: `FacesHost` (the faces' window host, and the hooks the sidecar sets) and the engine classes the faces call |
| `generator/` | the generator, and `run.sh` |
| `generator.tests/` | its tests, over a small fixture engine tree |
| `RynthCore.Faces.csproj` | the faces assembly: the carried files linked from `third_party`, the generated code, the facade, and the engine's fonts |

The generated code (copies, carvings, stubs, rewritten files and the carried file list for MSBuild) goes to
`third_party/build/faces-gen` and is never committed. Only the two lists and the facade are.

## A new RynthCore snapshot

1. Move the pins in the repository's `pins` and run `bridge/patches/apply.sh`.
2. Run `faces/generator/run.sh`. It fails if a rewrite's text is gone (fix the rule), and it rewrites
   `carried.txt` and `boundary.txt`.
3. Read the two diffs:
   - a new `stub` row is something a face now calls that nothing answers: it shows "not available" in the
     sidecar's log, and needs a hand facade member if the face needs it;
   - a `hand` member whose signature changed upstream is a compile error.
4. Build and test (`bridge/build.ps1`), then commit the lists with the facade changes.

`--check` (as `bridge/build.ps1` runs it for the pinned release) fails instead of rewriting when either list
changed. For a newer release than the pins (the release workflow's builds), the build rewrites them and shows
the two diffs in its log.

A new face that carries far more than its own files is reaching a hub. `faces/generator/run.sh --why
<file>` (engine-relative, e.g. `UI/AvaloniaOverlay.cs`) prints the chain of uses that carried it from a seed;
cut the hub, and answer what the face takes from it by hand.

## The rules the generator follows

- **Carried:** every file the faces' seed files reach through the types they use, inside `carry`, and not
  cut. Files are carried whole, compiled from `third_party` as they are.
- **Copied:** a pure declaration found across a cut (enum, interface, delegate, record, struct, or a
  source-generated JSON context), an enum, delegate, struct or record from outside the carried folders (their
  values and shape matter), and a class named in
  `copy` (a data class, a data source or a face living in a cut file; each is a root, needed or not, and a
  name the engine lacks is an error), copied whole with the `using`s it uses, and followed like carried code.
- **Carved:** a type named in `carve` keeps only the members the carried code uses. Its static constructor
  keeps the statements that touch kept state (the type's fields and properties) and no other, except fields
  that bring nothing in (pointers, primitives, strings, enums), which are kept with the statement; the type's
  own methods and events those statements use are kept with them. A carving keeps its base class, not its
  interfaces (the members that implement them may not be kept).
- **Split:** a partial type with some files carried and some cut has its carried files carried; what it uses
  from the cut ones is carved when the type is listed in `carve`, else answered by hand or stubbed. So a reset of all its cached export pointers when the
  plugins unload stays whole.
- **Answered:** everything else the carried code uses across the cut is a `hand` facade member, or a stub of
  the same signature. Facade types are `partial`, so a stub and a hand member can share a type, and the hand
  one wins.
- **Rewritten:** `[[rewrite]]` rules replace a literal text in a copy of one carried file; the text must be
  there exactly once. They cover the fonts folder, the settings folders, the Settings
tabs shown, the `client_portal.dat` folder, the chat's clipboard and beep, and the number fields whose Enter
asserts (`FacesImGui`). The generator refuses a carried file that names a user or data folder
(application data, documents, the profile) without a rewrite to `FacesData.Folder`, so a new face can't write
into a player's own RynthCore settings.

## How the sidecar hosts them

`bridge/sidecar/PluginWindows.cs`, with faces named:
1. it hands the facade the plugins' exports (from RynthCore.Headless's plugin host), the player's pose (from
   the fed world model), its log, and the font upload;
2. it hands them the player's selection and the objects around (`FacesHost.Objects`,
   `bridge/sidecar/HostObjects.cs`), as the plugin API answers them, for the faces that read the client's
   objects; a face's click to select (the radar's) is a select request through the session, made at the next
   step;
3. after each frame's plugin tick, `FacesHost.Step()` runs the faces' data hub, which calls the plugins'
   exports, inside the plugins' own host context (so what a plugin logs or asks while answering is its own
   character's);
4. in the bridge's ImGui frame, after the plugins draw, `FacesHost.Draw()` draws each open face; while a
   plugin draws, `FacesHost.DrawSettingsDrawer` answers its dashboard's drawers.

When the sidecar's windows close, `FacesHost.Stop()` closes the faces and forgets them, so a host started
again (the tests start several) builds its fonts and faces afresh in its own ImGui context.

The export binder refuses lookups while the faces draw, as in the engine. The bridge turns ImGui's
error-recovery asserts off, so a face (or a plugin) that throws mid-window is recovered from at the frame's
end instead of ending the process. The face's exception is logged as `[faces] <face>: Draw: …`.

## Testing

`bridge/tests` runs each face over the stand-in RynthAi (`bridge/tests/fakeai`; the tracker over
`bridge/tests/faketracker`), which answers the faces' exports with fixed data and logs each command. The faces' layout is upstream's, so a test finds a control by
sweeping clicks over the window until the command arrives. The faces' data hub polls on a clock, and a
test's frames take no time, so a test that hands a stand-in new data asks every source to refresh. With
`DATS` set to a folder holding `client_portal.dat`, the Classic test also
waits for its retail pictures. To see what a face drew, set `FACES_SHOT` to a
folder: each faces test writes its last frame there as a PNG, drawn in software from the frame the host was
sent.
