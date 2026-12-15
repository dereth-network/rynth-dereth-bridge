# Rynth Dereth Bridge

Runs the plugins of your own Rynth install (RynthAi and the rest) in Dereth. It finds Rynth where its installer put
it and loads the plugins from there, as they are.

- **Needs:** Rynth (RynthCore and RynthSuite) installed on this computer. This release is built for Rynth
  @RYNTH@; a later Rynth whose plugins need a newer host stays off, and says so, until the next release here.
- **Turn it on:** `/plugin enable rynth.dereth-bridge`. The plugins your Rynth loads come up, with their commands (`/ra`,
  `/mt`, `/vt` and the rest) and windows, whether your character is at the character screen or already in the world.
- **Your settings:** the plugins use your Rynth's own profiles, metas, routes, loot rules and scripts, in its
  RynthSuite folder, as your Rynth does: a change made in Dereth is there in the retail client too. The first start
  copies that folder's files (not its programs) to `plugin-data\rynth.dereth-bridge\backup` in Dereth's settings
  folder. Rynth's own window layout and engine settings stay apart, since Dereth draws the windows itself.
- **Settings file** (optional), `plugin-data\rynth.dereth-bridge\bridge.json`:
  - `install`, `suite`: where Rynth is, when it isn't where its installer said;
  - `plugins`: which plugins to load (names such as `"RynthAi"`, or paths), else the ones your Rynth loads;
  - `dats`: the folder of the game's data files, when the Dereth launcher's library doesn't have them;
  - `navData`: `"off"` for no RynthNav map;
  - `faces`, `openFaces`, `windows`, `commands`: which of Rynth's panels it hosts and opens, which plugin windows it
    shows, and commands to give the plugins once in the world.

This is a stopgap until RynthLink, Rynth's own host for other clients, takes over.
