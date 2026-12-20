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
#   0001-bridge-friends.patch     a file of its own: RynthCore.Headless's internals are the sidecar's to reach
#                                (InternalsVisibleTo rynth-sidecar and its tests), as they are RynthCore's own
#                                programs'; the sidecar's game session (FedSession) is a GameSession of RynthCore's
#   0002-container-orders.patch  GetContainerOrder answers any container whose contents the server listed (each
#                                side pack's ViewContents at login, a chest's once opened), kept with the moves
#                                since, as well as the player's own lists (RynthSort orders the items in side packs)
#   0003-plugin-file-share.patch a plugin's file (and its .pdb) is opened as the engine opens it, shared for writing and
#                                deleting, so an update can rename or replace it even while it loads
#   0004-charged-spell-pages.patch  the player's description reads each spell book page as the client does: one float,
#                                or the older page of three a world with spell charges writes (the Launch worlds), which
#                                left the description unread and the plugins never logged in
#
# Everything else the bridge needs of RynthCore's host is the sidecar's own: its game session, and the API table
# entries it answers, written over RynthCore's table before the plugins load (bridge/sidecar/BridgeTable.cs).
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
