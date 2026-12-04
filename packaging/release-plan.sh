#!/usr/bin/env bash
set -euo pipefail

stable_pattern='^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'
publish=false
prerelease=true
number=''
merged=''

if [[ "$GITHUB_EVENT_NAME" == push && "$GITHUB_REF" == refs/tags/* ]]; then
  tag=$GITHUB_REF_NAME
  if [[ ! "$tag" =~ $stable_pattern ]]; then
    echo 'build=false' >> "$GITHUB_OUTPUT"
    exit 0
  fi
  publish=true
  prerelease=false
else
  base=0.1.0
  # Once a stable version exists, the main branch snapshots are candidates for its next patch.
  latest=$(git tag --merged "$GITHUB_SHA" | awk '/^v[0-9]+\.[0-9]+\.[0-9]+$/' | sort -V | tail -n 1)
  if [[ "$latest" =~ $stable_pattern ]] && [[ "$(printf '%s\n' "v$base" "$latest" | sort -V | tail -n 1)" == "$latest" ]]; then
    IFS=. read -r major minor patch <<<"${latest#v}"
    base="$major.$minor.$((patch + 1))"
  fi

  if [[ "$GITHUB_EVENT_NAME" == push ]]; then
    # The association can lag the push event. A direct push has no matching merged PR.
    for attempt in {1..6}; do
      pulls=$(gh api --paginate --slurp "repos/$GITHUB_REPOSITORY/commits/$GITHUB_SHA/pulls")
      record=$(jq -r --arg sha "$GITHUB_SHA" --arg base "$GITHUB_REF_NAME" '
        [.[][] | select(.base.ref == $base and .merged_at != null and .merge_commit_sha == $sha)]
        | first | select(. != null) | [.number, .merged_at] | @tsv' <<<"$pulls")
      if [[ -n "$record" ]]; then
        IFS=$'\t' read -r number merged <<<"$record"
        break
      fi
      if (( attempt < 6 )); then sleep 3; fi
    done
    if [[ -z "$number" ]]; then
      echo "No merged pull request is associated with this commit."
      echo 'build=false' >> "$GITHUB_OUTPUT"
      exit 0
    fi
    timestamp=$(date -u -d "$merged" '+%Y%m%d%H%M%S')
    tag="v$base-snapshot.$timestamp.$number"
    publish=true
  else
    tag="v$base-preview.$GITHUB_RUN_NUMBER"
  fi
fi

{
  echo 'build=true'
  echo "publish=$publish"
  echo "prerelease=$prerelease"
  echo "tag=$tag"
  echo "pr=$number"
  echo "merged=$merged"
  # The image name is part of the installed Compose and Unraid configurations.
  owner=${GITHUB_REPOSITORY%%/*}
  echo "image=ghcr.io/${owner,,}/manga-organizer"
} >> "$GITHUB_OUTPUT"
