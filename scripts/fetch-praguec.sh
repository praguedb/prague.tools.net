#!/usr/bin/env bash
# fetch-praguec.sh [VERSION]
#
# Downloads the praguec release archives this package bundles, verifies each one
# against the release's .sha256 file and its GitHub build-provenance attestation,
# and unpacks the binaries to artifacts/praguec/<version>/<rid>/.
#
# VERSION defaults to the pin in praguec.version. Needs gh (authenticated),
# sha256sum or shasum, and unzip or python3 (Git Bash on Windows has no unzip). Set PRAGUEC_SKIP_ATTESTATION=1 to skip `gh attestation
# verify`, for a machine where gh lacks the attestation command; CI never sets it.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="${1:-$(tr -d '[:space:]' < "$root/praguec.version")}"
repo="praguedb/praguec"
tag="v$version"
dest="$root/artifacts/praguec/$version"

# praguec archive suffix -> .NET runtime identifier.
platforms=(
  "linux-x86_64:linux-x64"
  "linux-aarch_64:linux-arm64"
  "osx-x86_64:osx-x64"
  "osx-aarch_64:osx-arm64"
  "win64:win-x64"
  "win-aarch_64:win-arm64"
)

if command -v sha256sum >/dev/null; then sha() { sha256sum "$@"; }; else sha() { shasum -a 256 "$@"; }; fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

patterns=(-p "praguec-$version.sha256")
for p in "${platforms[@]}"; do patterns+=(-p "praguec-$version-${p%%:*}.zip"); done
gh release download "$tag" -R "$repo" -D "$work" "${patterns[@]}"

for p in "${platforms[@]}"; do
  zip="praguec-$version-${p%%:*}.zip"
  rid="${p##*:}"

  want="$(awk -v f="$zip" '$2 == f { print $1 }' "$work/praguec-$version.sha256")"
  [[ -n "$want" ]] || { echo "error: $zip is not in praguec-$version.sha256" >&2; exit 1; }
  got="$(sha "$work/$zip" | awk '{ print $1 }')"
  [[ "$got" == "$want" ]] || { echo "error: $zip sha256 $got, release says $want" >&2; exit 1; }

  if [[ "${PRAGUEC_SKIP_ATTESTATION:-}" != 1 ]]; then
    gh attestation verify "$work/$zip" -R "$repo" >/dev/null
  fi

  exe="praguec"; [[ "$rid" == win-* ]] && exe="praguec.exe"
  rm -rf "$dest/$rid" && mkdir -p "$dest/$rid"
  if command -v unzip >/dev/null; then
    unzip -q -j "$work/$zip" "bin/$exe" -d "$dest/$rid"
  else
    python3 -I -m zipfile -e "$work/$zip" "$work/$rid"
    mv "$work/$rid/bin/$exe" "$dest/$rid/$exe"
  fi
  chmod +x "$dest/$rid/$exe"
  echo "$rid  $exe  $got"
done

echo "praguec $version -> ${dest#"$root/"}"
