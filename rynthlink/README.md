# rynthlink-bridge

Rynth in [Dereth](https://dereth.network): RynthAi and the rest of the Rynth suite play a character in the Dereth
client, run by the Rynth author's own **rynth-host** and spoken to over **RynthLink**, the author's protocol for
clients other than the retail one. Nothing of Rynth is changed or patched.

```
 Dereth client                 rynthlink-bridge                       rynth-host (RynthCore)
 ┌──────────────────┐  plugin   ┌────────────────────────┐  RynthLink  ┌─────────────────────────┐
 │ server connection│ contract  │ a Dereth plugin in its │  loopback   │ RynthAi, RynthNav, ...  │
 │ movement, drawing│ ◀───────▶ │ own process (mirror    │ ◀─────────▶ │ its own picture of the  │
 │ one action queue │ loopback  │ mode) + a link client  │             │ world, the engine's     │
 └──────────────────┘           └────────────────────────┘             │ windows, ImGui          │
                                                                        └─────────────────────────┘
```

- **Dereth to Rynth:** every message the client received (`SERVER_MESSAGE`), the player's place, the server's clock,
  the selection and the camera (`POSE`, `SERVER_TIME`, `SELECTION`, `CAMERA`), the game actions the player sent by
  hand (`OWN_ACTION`), Rynth's typed commands (`/ra`, `/vt`, `/mt`, `/ub`, `/rynth` and each plugin's own,
  `COMMAND`), and the player's mouse and keys over Rynth's windows (`UI_VIEW`, `UI_INPUT`).
- **Rynth to Dereth:** each game action Rynth asks for is read and made one of Dereth's typed plugin actions
  (`act.use`, `magic.cast`, `items.move`, `combat.attack`, `vendor.buy`, ...), which Dereth carries out under its
  own action queue, pacing and the world's policy. **No bytes from Rynth reach the server**; an action Dereth has
  no equivalent for is refused. Rynth's movement keys become Dereth's held motions, its chat lines Dereth's chat,
  its ImGui windows Dereth's windows of a plugin's own drawing, and its route lines and rings Dereth's world drawing.
- **Joining late:** enabled after the character is in the world, the bridge asks Dereth for the state so far (Dereth
  0.5.7 and later always has it) and hands it to Rynth as RynthLink's replay, so Rynth starts as if it
  had been there from the login. The bridge keeps the session's messages from the character list on, each object's
  latest position only, and replays them again whenever Rynth is reached in the world, as after rynth-host restarts.
  Only past 64 MiB of that history, until the next login, does Rynth ask for a relog.
- **Before the login,** Dereth doesn't know the account yet; the bridge waits for it (up to a minute), keeping the
  messages meanwhile, and says hello to Rynth with it.

It speaks RynthLink protocol 1, draft 0.5, offering every capability the draft names: `move`, `jump`, `select`,
`ui`, `own_actions`, `action_results`, `draw3d` and `replay`.

## What you need

- Windows, and .NET 8 or later (rynth-host itself needs .NET 10).
- **rynth-host and x64 builds of the Rynth plugins,** from the `rynthhost` branches of RynthCore and RynthSuite, as
  RynthLink's README says. rynth-host isn't in a Rynth release yet.
- A Dereth client that runs plugins in their own process (Dereth's plugin API 0.16 and later).

## Install

```powershell
.\install.ps1 -Settings "$env:APPDATA\Dereth\client"
```

`-Settings` is the client's settings folder (`DERETH_SETTINGS_DIR` when that is set). It builds the bridge and
installs it as the package `rynthlink.bridge` in that folder's `plugins`. `-Plugins RynthSort,RynthTracker` asks
rynth-host for optional plugins.

## Use

1. Start rynth-host as RynthLink's README says, for example:

   ```powershell
   rynth-host\rynth-host --plugin plugins\RynthNav\RynthCore.Plugin.RynthNav.dll --plugin plugins\RynthAi\RynthCore.Plugin.RynthAi.dll
   ```

2. Start Dereth and log in. Once, type `/plugin enable rynthlink.bridge`; Dereth remembers it and starts the bridge
   with the client from then on.
3. Rynth's commands work in Dereth's chat: `/ra start`, `/vt nav load <route>`, `/rynth`, and the rest. `/rui` shows
   or hides Rynth's windows.

The bridge finds rynth-host through the file rynth-host writes, `%LOCALAPPDATA%\RynthCore\link.json`. Started
before rynth-host, it keeps trying every 5 seconds.

## Settings

All optional: `bridge.json` beside the program, or the environment.

| `bridge.json` | environment | |
|---|---|---|
| `discovery` | `RYNTHLINK_DISCOVERY` | the file rynth-host wrote its port and token to (its `--discovery`) |
| `datDir` | `RYNTHLINK_DAT_DIR` | the dat folder told to rynth-host (its own `--ac-folder` wins) |
| `plugins` | `RYNTHLINK_PLUGINS` | optional plugins to ask rynth-host for, by name |
| `panels` | `RYNTHLINK_PANELS` | `false` to start with Rynth's windows hidden |
| `log` | `RYNTHLINK_LOG` | the log file; by default `rynthlink-bridge.log` in the plugin's data folder |
| | `RYNTHLINK_LOG_CHAT` | `true` to log Rynth's chat lines too |
| | `RYNTHLINK_TRACE` | a file to trace every message, action and frame that crosses |

## What it can't do yet

RynthLink 0.5 has no frame for these, so Rynth goes without them in any client:

- the client's own chat lines (refusals it prints, its notices); Rynth sees the server's lines only;
- whether the character's body is still busy with a motion (the engine's cast pacing);
- picks in the world, the game's own pages, the keymap and shortcuts, the camera's actions, the radar's place, the
  world's light;
- a refusal the client makes after it has queued an action: the link client answers `SEND_ACTION_TRACKED` at
  once, so the bridge reports what it could not read or has no action for, and Rynth's busy watchdog covers the rest;
- each window's own rectangle: Rynth's whole frame is one Dereth window, which takes the pointer only where
  something of it is drawn.

## Layout

| path | what |
|---|---|
| `src/RynthLinkBridge/` | the bridge |
| `tests/RynthLinkBridge.Tests/` | its tests (`dotnet test tests/RynthLinkBridge.Tests`) |
| `vendor/RynthLink/` | RynthLink's C# link client, unchanged (MIT, its author's) |
| `../bridge/sdk/RemotePlugin.Sdk/` | the .NET client of Dereth's plugin contract (MIT), shared with the stopgap |
| `package/plugin.toml` | the Dereth package's manifest |
| `install.ps1` | build and install |

## License

MIT; see `LICENSE`. `THIRD-PARTY-NOTICES.md` lists what is included under its own license.
