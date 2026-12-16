#!/usr/bin/env bash
# RynthCore and RynthSuite in third_party/ (ignored by git) at the Rynth release a pins file names, with
# the bridge's patches applied to RynthCore in order:
#
#   bridge/patches/apply.sh [--pins <file>] [--reset]
#
# The pins file is the repository's own (pins) unless --pins names another; scripts/rynth.sh finds each
# release's commit. --reset first puts RynthCore's tree back to the release. The set applied is kept as
# the commit and the patches' hash in RynthCore's .git/rynth-patches: when they are the ones applied,
# nothing is done; otherwise the tree goes back to the release and they are applied in order (a later
# patch may change what an earlier one did, so they can't be checked one by one). A patch that does not
# apply stops it, naming the patch and the places it no longer fits.
#
#   0001-udplink-loopback.patch  a loopback server gets a loopback-bound UDP socket
#   0002-world-source.patch      the host takes an IWorldSource where it took the UDP
#                                ClientSession (raw messages in, frame facts in, requests out);
#                                ClientSession is one, the sidecar's FedSession the other
#   0003-plugin-windows.patch    the plugin host takes an ImGui context for its plugins and
#                                runs their drawing (RynthPluginRender, RynthPluginRenderEmbed)
#                                inside its caller's ImGui frame
#   0004-settings-drawer.patch   the plugin host takes a RenderSettingsDrawer for the API
#                                table, the dashboard drawers' bodies a host draws
#   0005-host-commands.patch     the host context takes its own chat commands (/rc) before
#                                the plugins see the line
#   0006-icon-texture.patch      the plugin host takes a GetIconTexture for the API table (the icons a host
#                                draws for its plugins)
#   0007-set-panel-open.patch    the plugin host takes a SetPanelOpen for the API table (a plugin's buttons
#                                that open, close or ask about a panel by its key)
#   0008-vendor-desk.patch       the world source may have a vendor desk (IVendorDesk), and the API table's
#                                vendor slots read and ask it (the sidecar's is the plugin contract's)
#   0009-player-trade.patch      the world model follows a trade between players from the server's trade
#                                events, and the API table's trade slots read it and ask the world source
#   0010-screen-and-theme.patch  the world source may have a window (ScreenView: its size, the camera, the
#                                radar) the API table's GetViewportSize, WorldToScreen and GetRadarRect read;
#                                the plugin host takes a GetUiColor and a GetUiFont for the table
#   0011-world-drawing.patch     the API table's Nav3D slots draw into one frame for the plugins (WorldDrawing),
#                                cleared before their tick and committed after it, as the engine's is
#   0012-panel-entries.patch     the plugin host takes the table's panel entries (PanelTextSize, PanelScale,
#                                PanelDragWithLastItem, SetPanelPopOut) and reads each plugin's manifest
#   0013-server-slots.patch      the API table's server slots (v93): GetMonsterHealth from the server's UpdateHealth,
#                                SetServerMessageInterest (whole messages on a plugin's RynthPluginOnServerMessage),
#                                GetServerStateJson (no server known), GetVTankState (none), and the salvage panel
#                                as the one request its Salvage button sends
#   0014-unreached-slots.patch   v100: the sticky confirmation arm (v97), GetCreatureAttributes from an assess's
#                                creature profile, GetPlayerPick from the player's own selections; AcPanel through
#                                the world source's pages (IRetailPanels); the plugin host takes a DropTarget; the
#                                world's light and the web panel answer that this host has none
#   0015-training.patch          spending experience (v79): GetTrainingInfo from the player's description and the
#                                portal XpTable and SkillTable, Raise and TrainSkill through the world source's
#                                trainer (ITrainer), checked against the cost the caller confirmed
#   0016-world-picks-and-camera.patch  the world source's picks in the world (WorldPicked: GetPlayerPick kind 2)
#                                and its camera (IClientCamera: CameraAction, v99)
#   0017-script-window-entries.patch  the plugin host takes the table's script-window entries (UiSubmit,
#                                UiPollEvents, UiGetInfo) and names the plugin it is calling (Calling)
#   0018-animating.patch         the world source may read the client's body (Animating: a motion it was given
#                                still playing), and GetCastBusyState is busy while it does, as well as from a
#                                cast until its UseDone, as the engine's gate reads the client's motion queue
#   0019-container-orders.patch  GetContainerOrder answers any container whose contents the server listed (each
#                                side pack's ViewContents at login, a chest's once opened), kept with the moves
#                                since, as well as the player's own lists (RynthSort orders the items in side packs)
#   0020-character-titles.patch  GetCharacterTitles from the server's title table (login) and each title since, not
#                                "not seen yet" (RynthOracle's Titles tab)
#   0021-shortcuts-and-keys.patch  the plugin host takes the table's shortcut and key entries (GetShortcuts,
#                                ShortcutAction, GetActionKeys, KeyCapture, SetActionKey; the sidecar's are the
#                                contract's toolbar and bindings)
#   0022-cast-slot.patch         a plugin's cast waits in one slot for the next tick, held while the world source's
#                                body still plays a motion and dropped after 3 s, as RynthCore's engine holds it
#                                (AcMainThreadQueue's cast slot); the client itself sends a cast at once
#   0023-world-light.patch       the world source may have the client's world light (IWorldLight): SetAmbientLightFloor
#                                and GetAmbientLight through it (the sidecar's is the contract's world.light), and the
#                                floor goes back to none when the plugins unload, as the engine's does
#   0024-cast-after-plugins.patch  the cast slot is drained again after the plugins' tick, so a cast a plugin asks
#                                for with nothing to wait for goes in that tick, as the engine sends it at the first
#                                game tick after its plugin pump queued it
#   0025-chat-burst.patch        a plugin's chat lines go as the engine's off-thread path lets them (its
#   0026-api-version-override.patch  the table reports RYNTH_HEADLESS_API (at most 101, whose table is v100's layout)
#                                when set, so plugins built for 101 load; unset, the host reports 100 as before.
#                                The bridge sets it from the install's own PluginShared
#   0027-plugin-file-share.patch a plugin's file (and its .pdb) is opened as the engine opens it, shared for writing and
#                                deleting, so an update can rename or replace it even while it loads
#   0028-account-name.patch      the host context's account name (GetAccountName) can be set after it is made: the
#                                sidecar learns the player's account from the client once it knows it
#   0029-charged-spell-pages.patch  the player's description reads each spell book page as the client does: one float,
#                                or the older page of three a world with spell charges writes (the Launch worlds), which
#                                left the description unread and the plugins never logged in
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
root="$(cd "$here/.." && pwd)"
tp="$root/third_party"
pins="$root/pins"
reset=""
while [ $# -gt 0 ]; do
  case "$1" in
    --pins) pins="$2"; shift 2 ;;
    --reset) reset=1; shift ;;
    *) echo "usage: apply.sh [--pins <file>] [--reset]" >&2; exit 2 ;;
  esac
done
rynth=(bash "$root/scripts/rynth.sh")
core_release="$("${rynth[@]}" pin "$pins" rynthcore)"
suite_release="$("${rynth[@]}" pin "$pins" rynthsuite)"
core_commit="$("${rynth[@]}" commit RynthCore "$core_release")"
suite_commit="$("${rynth[@]}" commit RynthSuite "$suite_release")"
echo "apply: RynthCore $core_release ($core_commit), RynthSuite $suite_release ($suite_commit)"

git -C "$tp/RynthSuite" checkout -q --force "$suite_commit"
stamp="$tp/RynthCore/.git/rynth-patches"
want="$core_commit $(cat "$here"/patches/*.patch | sha256sum | cut -d' ' -f1)"
if [ -z "$reset" ] && [ "$(cat "$stamp" 2>/dev/null)" = "$want" ] \
   && [ "$(git -C "$tp/RynthCore" rev-parse HEAD 2>/dev/null)" = "$core_commit" ]; then
  echo "apply: the patches are applied"
  exit 0
fi
rm -f "$stamp"
git -C "$tp/RynthCore" checkout -q --force "$core_commit"
git -C "$tp/RynthCore" reset -q --hard
git -C "$tp/RynthCore" clean -qfd src
for p in "$here"/patches/*.patch; do
  name="$(basename "$p")"
  if ! out="$(git -C "$tp/RynthCore" apply "$p" 2>&1)"; then
    echo "$out" >&2
    msg="$name does not apply to RynthCore $core_release: the code it changes has changed upstream. Make the patch again against this release (README.md, \"A new Rynth release\")."
    echo "apply: $msg" >&2
    if [ "${GITHUB_ACTIONS:-}" = true ]; then
      echo "::error title=A patch does not apply::$msg $(echo "$out" | grep -E '^error:' | tr '\n' ' ')"
    fi
    exit 1
  fi
  echo "apply: $name applied"
done
echo "$want" > "$stamp"
