#!/usr/bin/env bash
# next-version.sh [PRERELEASE]
#
# Prints the next release as KEY=VALUE lines (version, tag, previous, praguec,
# prerelease), for $GITHUB_OUTPUT. Reads only praguec.version and git tags, so it
# runs the same on a laptop as in the release workflow.
#
#   PRERELEASE  true | false (default)   true cuts one of our own release candidates
#
# A Prague.Tools version is the bundled praguec's version plus one more number of
# our own: <praguec>.<N>. N starts at 0 for each praguec version and counts our
# releases on top of it. praguec 0.1.0-rc.1 gives 0.1.0-rc.1.0, 0.1.0-rc.1.1, ...;
# moving the pin to praguec 0.1.0 starts again at 0.1.0.0.
#
# Our own candidates are <praguec>.<N>-rc.M, for the N the next release would take:
# 0.1.0.0, then 0.1.0.1-rc.1, 0.1.0.1-rc.2, 0.1.0.1. Two cases are refused because
# the version would sort above its own final release or below older packages:
#   - praguec is a pre-release: a suffix on a pre-release label sorts higher, so
#     0.1.0-rc.1.1-rc.1 would outrank 0.1.0-rc.1.1. Every release on a praguec
#     pre-release is a pre-release already; release the next N.
#   - N is 0: NuGet writes 0.1.0.0-rc.1 as 0.1.0-rc.1, which sorts below the
#     0.1.0-rc.K.N packages. The candidates for <praguec>.0 are those packages.
set -euo pipefail

prerelease_input="${1:-false}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
praguec="$(tr -d '[:space:]' < "$root/praguec.version")"
[[ "$praguec" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || { echo "praguec.version: not a semver: $praguec" >&2; exit 1; }
esc="${praguec//./\\.}"

# Highest numbers, not counts: a deleted tag must not have its number reused.
last="$(git tag -l "v$praguec.*" | sed -nE "s/^v${esc}\.([0-9]+)$/\1/p" | sort -n | tail -n1 || true)"
n=$(( ${last:--1} + 1 ))

if [[ "$prerelease_input" == true ]]; then
  if [[ "$praguec" == *-* ]]; then
    echo "praguec $praguec is a pre-release, so $praguec.$n already is one; release without prerelease" >&2
    exit 1
  fi
  if (( n == 0 )); then
    echo "the first release on praguec $praguec is $praguec.0, and NuGet would write $praguec.0-rc.M as $praguec-rc.M; release $praguec.0 itself, after testing it on praguec's own release candidates" >&2
    exit 1
  fi
  m="$(git tag -l "v$praguec.$n-rc.*" | sed -nE "s/^v${esc}\.$n-rc\.([0-9]+)$/\1/p" | sort -n | tail -n1 || true)"
  version="$praguec.$n-rc.$(( ${m:-0} + 1 ))"
else
  version="$praguec.$n"
fi

# Notes cover what changed since the nearest release in HEAD's history; a final's
# notes skip our own candidates before it, so they hold everything those carried.
# (v*.*.*.*-rc.* matches only ours: a praguec rc tag has two dots before its -rc.)
exclude=()
[[ "$version" != *.*.*.*-rc.* ]] && exclude=(--exclude 'v*.*.*.*-rc.*')
previous="$(git describe --tags --abbrev=0 --match 'v[0-9]*' ${exclude[@]+"${exclude[@]}"} HEAD 2>/dev/null || true)"
if [[ -n "$previous" && "$(git rev-list --count "$previous..HEAD")" == 0 ]]; then
  echo "nothing to release: HEAD is $previous" >&2
  exit 1
fi

if git rev-parse -q --verify "refs/tags/v$version" >/dev/null; then
  echo "tag v$version already exists" >&2
  exit 1
fi

prerelease=false
[[ "$version" == *-* ]] && prerelease=true

echo "version=$version"
echo "tag=v$version"
echo "previous=$previous"
echo "praguec=$praguec"
echo "prerelease=$prerelease"
