#!/usr/bin/env bash
# The author's Rynth releases, as github.com/tombohar/RynthCore and github.com/tombohar/RynthSuite mark
# them: each release is a commit on the main branch whose subject ends "release <n>", n being
# year.month.day.count ("Snapshot for release 2026.12.13.1"). The repositories are cloned into
# third_party/ the first time (without file contents, which a checkout fetches) and fetched each call.
#
#   scripts/rynth.sh pins [<n>]          the pins for RynthCore release n, or the newest when none is
#                                        named: it and the RynthSuite release it goes with (the newest
#                                        at or before it), as the pins file writes them
#   scripts/rynth.sh commit <repo> <n>   the commit of release n of RynthCore or RynthSuite
#   scripts/rynth.sh pin <pins> <key>    the release a pins file names for rynthcore or rynthsuite
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
tp="$root/third_party"

die() {
  echo "rynth.sh: $*" >&2
  [ "${GITHUB_ACTIONS:-}" = true ] && echo "::error title=Rynth release::$*"
  exit 1
}

sync() {
  local d="$tp/$1"
  if [ ! -d "$d/.git" ]; then
    mkdir -p "$tp"
    git clone -q --filter=blob:none --no-checkout "https://github.com/tombohar/$1.git" "$d" \
      || die "could not clone github.com/tombohar/$1"
  else
    git -C "$d" fetch -q origin || die "could not fetch github.com/tombohar/$1"
  fi
}

# "<n> <commit>" for each release of $1, newest commit first.
releases() {
  local d="$tp/$1" ref
  ref="$(git -C "$d" rev-parse -q --verify origin/HEAD || git -C "$d" rev-parse -q --verify origin/main)" \
    || die "$1 has no main branch"
  git -C "$d" log --format='%H %s' "$ref" \
    | sed -nE 's/^([0-9a-f]{40}) .*release ([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)[[:space:]]*$/\2 \1/p'
}

# Whether release $1 is at or before release $2.
not_after() {
  [ "$(printf '%s\n%s\n' "$1" "$2" | sort -V | tail -n 1)" = "$2" ]
}

pin() {
  local v
  [ -f "$1" ] || die "no pins file at $1"
  v="$(sed -nE "s/^[[:space:]]*$2[[:space:]]*=[[:space:]]*([0-9.]+)[[:space:]]*(#.*)?$/\1/p" "$1" | tail -n 1)"
  [ -n "$v" ] || die "$1 names no $2 release"
  echo "$v"
}

case "${1:-}" in
  pins)
    [ $# -le 2 ] || die "usage: rynth.sh pins [<release>]"
    sync RynthCore
    sync RynthSuite
    if [ -n "${2:-}" ]; then
      core="$2"
      releases RynthCore | awk -v n="$core" '$1 == n { found = 1 } END { exit !found }'         || die "RynthCore has no release $core (no commit on its main branch says \"release $core\")"
    else
      core="$(releases RynthCore | awk '{print $1}' | sort -V | tail -n 1)"
      [ -n "$core" ] || die "RynthCore has no release commits"
    fi
    suite=""
    for v in $(releases RynthSuite | awk '{print $1}' | sort -uV); do
      if not_after "$v" "$core"; then suite="$v"; fi
    done
    [ -n "$suite" ] || die "RynthSuite has no release at or before RynthCore's $core"
    echo "rynthcore = $core"
    echo "rynthsuite = $suite"
    ;;
  commit)
    [ $# -eq 3 ] || die "usage: rynth.sh commit RynthCore|RynthSuite <release>"
    sync "$2"
    c="$(releases "$2" | awk -v n="$3" '$1 == n { print $2; exit }')"
    [ -n "$c" ] || die "$2 has no release $3 (no commit on its main branch says \"release $3\")"
    echo "$c"
    ;;
  pin)
    [ $# -eq 3 ] || die "usage: rynth.sh pin <pins file> rynthcore|rynthsuite"
    pin "$2" "$3"
    ;;
  *)
    die "usage: rynth.sh pins [<release>] | commit <repo> <release> | pin <pins file> <key>"
    ;;
esac
