# Rynth Dereth Bridge

[![Release](https://github.com/dereth-network/rynth-dereth-bridge/actions/workflows/release.yml/badge.svg)](https://github.com/dereth-network/rynth-dereth-bridge/actions/workflows/release.yml)

Runs the plugins of your own [Rynth](https://github.com/tombohar/RynthCore) install (RynthAi and the
rest) in [Dereth](https://dereth.network), the Asheron's Call client. Rynth is Tom Bohar's; this
repository is Dereth Network's, and problems with it belong here, not with Rynth.

It's a stopgap until RynthLink, Rynth's own host for other clients, takes over: a Dereth plugin,
`rynth.dereth-bridge`, that runs a program beside the client. The program hosts RynthCore's plugin host
with its world fed by Dereth, loads your installed Rynth plugins from where Rynth's installer put them,
and draws their windows in Dereth's.

## For players

- **Needs:** Rynth (RynthCore and RynthSuite) installed on this computer, and a Dereth client that runs
  plugin programs. Windows only.
- **Install:** in Dereth's launcher, under Plugins, it is listed among Dereth's own plugins as "Rynth Dereth Bridge".
  Install it there; it updates on its own as Dereth's own plugins do. Or download
  `rynth.dereth-bridge-<version>.zip` from this repository's
  [releases](https://github.com/dereth-network/rynth-dereth-bridge/releases) and add it to the client's
  plugins.
- **Turn it on:** `/plugin enable rynth.dereth-bridge`, at the character screen or in the world.
- **Your settings:** the plugins use your Rynth's own profiles, metas, navs, loot and scripts, where your
  Rynth keeps them, so a change in Dereth is there in the retail client too. The first start backs that
  folder's files up into the plugin's data folder.
- **Which release:** each release here is built for one Rynth release and says which. When Rynth
  updates, a new release here follows by itself, usually within a few hours. Until it does, a Rynth
  whose plugins need a newer host than the bridge's stays off, and its log says so.
- **Logs:** `plugin-data\rynth.dereth-bridge\logs` in Dereth's settings folder.

The package's own README (`bridge/package/README.md`) lists its settings.

## How a release is made

A release starts from a tag, `<Rynth release>-<n>`, made where this repository is kept: GitHub's copy is a
mirror and never makes a tag of its own.

1. **The tag.** `.forgejo/workflows/rynth-tag.yml`, every hour, finds the author's newest Rynth release. Each
   one is a commit on the main branch of [RynthCore](https://github.com/tombohar/RynthCore) and
   [RynthSuite](https://github.com/tombohar/RynthSuite) whose subject ends "release <n>"
   (`scripts/rynth.sh`). When no tag starts with it, it tags `main` `<Rynth release>-1`. A fix to this
   repository is released by tagging the next number by hand. The mirror carries the tag to GitHub.
2. **The build.** `.github/workflows/release.yml`, when the tag arrives (or by hand, for a tag with no
   release yet), fetches both at that tag's Rynth release, applies the patches in `bridge/patches` (a patch that doesn't
   apply stops the run and names the patch), checks that the release's plugin API is one the bridge
   serves, and builds and tests the package (`bridge/build.ps1`);
3. **The release,** on the tag, such as `2026.12.13.1-1`, with:
   - the package's zip and its SHA-256;
   - `plugins.json`, the plugin list naming that zip;
   - `pins`, the Rynth releases it was built against.

Dereth's own plugin list includes
`https://github.com/dereth-network/rynth-dereth-bridge/releases/latest/download/plugins.json`, the
newest release's list, so Dereth's launcher offers the newest build as one of Dereth's own plugins.

The package's version is the release's numbers fitted into SemVer so that each release is newer
than the last: `year.(month*100+day).(count*100+n)`. `2026.12.13.1-2` is `2026.1213.102`.

### When a build fails

A failed run shows three ways:
- the run is red, with the reason at the top of its summary page (for a patch, which one, and where it
  no longer fits);
- GitHub mails a failed run to whoever its notification settings name (for a tag's run, the tag's pusher on GitHub, the mirror's account);
- the run opens an issue here, "The release build failed", or comments on the one still open.
  Watch this repository (Custom: Issues) to have it mailed to you.

Close the issue once a run succeeds; Actions > Release > Run workflow with the tag tries it again.

## RynthLink

RynthLink is Rynth's own protocol for clients other than the retail one, spoken by `rynth-host`, which
ships with Rynth since release 2026.12.19.2. `rynthlink/` is Dereth's side of it: a Dereth plugin in its
own process that connects to `rynth-host` and turns each game action Rynth asks for into one of Dereth's
own plugin actions. It uses RynthLink's C# client unchanged and patches nothing of Rynth. `rynth-host`
doesn't draw RynthCore's own panels yet (the world map, the mini map, the dungeon map and the rest of
the faces), so the bridge players install here stays the one above until it does.

## For contributors

### Layout

| Path | What |
|---|---|
| `pins` | the Rynth release this repository was last made against: RynthCore's and RynthSuite's release numbers |
| `scripts/rynth.sh` | finds Rynth's releases, and each one's commit, in the author's repositories |
| `bridge/patches/` | our changes to RynthCore, as patches, and `apply.sh`, which fetches RynthCore and RynthSuite into `third_party/` (never committed) at the pins and applies them |
| `bridge/sidecar/` | the program: RynthCore's headless plugin host fed by Dereth's plugin connection |
| `bridge/sdk/` | the .NET library for Dereth's plugin connection, and its ImGui bridge |
| `bridge/faces/` | RynthCore's own panels (the meta editor, nav, loot editor and the rest), compiled from RynthCore's source against a facade of ours by a generator (`faces/README.md`) |
| `bridge/launcher/` | `rynth-dereth-bridge.exe`, the package's program: unpacks the sidecar and starts it, 32-bit |
| `bridge/package/` | the package's manifest, README, license and notices |
| `bridge/tests/` | the sidecar's tests, over stand-ins for Rynth's plugins and a login built in code |
| `bridge/build.ps1` | builds and tests the package for one Rynth release; what the workflow runs |
| `bridge/install.ps1` | copies a build into a Dereth client's plugins, to try it |
| `rynthlink/` | the RynthLink bridge: Dereth driving Rynth's own `rynth-host` over RynthLink, with nothing of Rynth patched; not released yet (`rynthlink/README.md`) |

Other bridges to Rynth go beside `bridge/`, each in a folder of its own, sharing `pins`,
`scripts/` and `third_party/`.

### Building

On Windows, with Git for Windows, the .NET 10 SDK, Rust with the `i686-pc-windows-msvc` target
(and Visual Studio's C++ tools), and `dereth-plugin`, the author's tool from a Dereth release:

```text
bridge\build.ps1 -DerethPlugin <path to dereth-plugin.exe>
bridge\install.ps1
```

`build.ps1` builds the release `pins` names into `out\`; `-Pins <file>` builds another, and
`-Release <Rynth release>-<n>` gives the package that release's version, as the workflow does.
`-SkipTests` skips the tests.

### A new Rynth release

The workflow builds each new release by itself. When it fails:

1. `bash scripts/rynth.sh pins > pins` pins the newest release;
2. `bash bridge/patches/apply.sh` says which patch no longer applies, and leaves the ones before it
   applied in `third_party/RynthCore`. If the release does that job itself now, drop the patch. Else make
   it again against the new release, or better do it in the sidecar instead (the plugins' table entries
   are the sidecar's own, `bridge/sidecar/BridgeTable.cs`): commit the
   earlier ones there (`git -C third_party/RynthCore commit -qam earlier`), apply it with
   `git apply --reject`, finish the rejected parts by hand, then write it again with
   `git -C third_party/RynthCore add -N . && git -C third_party/RynthCore diff > bridge/patches/<its name>`.
   Run `apply.sh` again for the next;
3. `bridge\build.ps1` builds it. For the panels it shows what changed in `faces/carried.txt` and
   `faces/boundary.txt` (`faces/README.md`, "A new RynthCore snapshot");
4. commit, and run the workflow by hand (with "Release it again" when a release here already has it).

A Rynth release whose plugin API is newer than the bridge serves (`HighestApi` in
`bridge/sidecar/DerethBridge.cs`) stops the build: the host's table needs the new version's entries first.

## License

MIT, in `LICENSE`, for this repository's own code. The patches change RynthCore's code, which is MIT
(Copyright (c) 2026 Tom Bohar). RynthCore and RynthSuite are fetched at build time and never kept
here. What a built package carries of others' is in `bridge/package/THIRD-PARTY-NOTICES.md`, and
`THIRD-PARTY-NOTICES.md` says what this repository holds of others'.
