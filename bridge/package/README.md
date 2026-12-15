# Rynth Dereth Bridge

Runs the plugins of your own Rynth install (RynthAi and the rest) in Dereth. It finds Rynth where its installer put
it and loads the plugins from there, as they are; it never writes into the Rynth folders.

- **Needs:** Rynth (RynthCore and RynthSuite) installed on this computer. This release is built for Rynth
  @RYNTH@; a later Rynth whose plugins need a newer host stays off, and says so, until the next release here.
- **Turn it on:** `/plugin enable rynth.dereth-bridge`. The plugins your Rynth loads come up, with their commands (`/ra`,
  `/mt`, `/vt` and the rest) and windows, whether your character is at the character screen or already in the world.
- **Its own settings:** Rynth's profiles, metas, routes and loot rules used here are kept apart from your Rynth's, in
  this plugin's data folder (`plugin-data\rynth.dereth-bridge` in Dereth's settings folder): `RynthSuite\RynthAi\...` as in
  Rynth's own folder. The Dereth launcher's Plugins page offers to import yours from `C:\Games\RynthSuite`: settings
  profiles, metas, navs, loot and buff profiles, each with its own Import button. Your Rynth's own files are only
  copied, never changed. From another install folder, copy them by hand.
- **Settings file** (optional), `plugin-data\rynth.dereth-bridge\bridge.json`:
  - `install`, `suite`: where Rynth is, when it isn't where its installer said;
  - `plugins`: which plugins to load (names such as `"RynthAi"`, or paths), else the ones your Rynth loads;
  - `dats`: the folder of the game's data files, when the Dereth launcher's library doesn't have them;
  - `navData`: `"off"` for no RynthNav map;
  - `faces`, `openFaces`, `windows`, `commands`: which of Rynth's panels it hosts and opens, which plugin windows it
    shows, and commands to give the plugins once in the world.

This is a stopgap until RynthLink, Rynth's own host for other clients, takes over.
