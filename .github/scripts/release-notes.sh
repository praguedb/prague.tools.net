#!/usr/bin/env bash
# release-notes.sh PREVIOUS TAG PRAGUEC_VERSION
#
# Markdown release notes for the commits in PREVIOUS..HEAD, grouped the way praguec's
# GoReleaser config groups them: breaking changes, features, fixes, other changes.
# docs, test, chore and ci commits and merges are left out. Each line names the
# author's GitHub login when GitHub knows one, never an e-mail address.
#
# Needs GITHUB_REPOSITORY and an authenticated gh for the logins; without them the
# lines carry no author.
set -euo pipefail

previous="${1:-}"
tag="$2"
praguec="$3"
range="${previous:+$previous..}HEAD"

declare -a breaking=() features=() fixes=() other=()
while IFS=$'\t' read -r sha subject; do
  [[ -z "$sha" ]] && continue
  [[ "$subject" =~ ^Merge\  ]] && continue
  [[ "$subject" =~ ^(docs|test|chore|ci)(\(.*\))?: ]] && continue
  login=""
  if [[ -n "${GITHUB_REPOSITORY:-}" ]]; then
    login="$(gh api "repos/$GITHUB_REPOSITORY/commits/$sha" --jq '.author.login // empty' 2>/dev/null || true)"
  fi
  line="- $subject (${sha:0:7})${login:+ @$login}"
  if [[ "$subject" =~ ^[a-z]+(\(.*\))?!: ]]; then breaking+=("$line")
  elif [[ "$subject" =~ ^feat(\(.*\))?: ]]; then features+=("$line")
  elif [[ "$subject" =~ ^fix(\(.*\))?: ]]; then fixes+=("$line")
  else other+=("$line")
  fi
done < <(git log --reverse --format='%H%x09%s' "$range")

section() {
  local title="$1"; shift
  (( $# == 0 )) && return
  printf '### %s\n\n' "$title"
  printf '%s\n' "$@"
  printf '\n'
}

printf '## Changelog\n\n'
section "Breaking changes" ${breaking[@]+"${breaking[@]}"}
section "Features" ${features[@]+"${features[@]}"}
section "Fixes" ${fixes[@]+"${fixes[@]}"}
section "Other changes" ${other[@]+"${other[@]}"}

cat <<NOTES
## Install

Bundles [praguec $praguec](https://github.com/praguedb/praguec/releases/tag/v$praguec).

\`\`\`xml
<PackageReference Include="Prague.Tools" Version="${tag#v}" />
\`\`\`

Verify the package's build provenance with
\`gh attestation verify Prague.Tools.${tag#v}.nupkg --repo $GITHUB_REPOSITORY\`.
NOTES
