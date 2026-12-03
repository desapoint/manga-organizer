#!/usr/bin/env bash
set -euo pipefail

artifacts=${1:?Pass the directory containing the packaged release assets}

if existing=$(gh release view "$TAG" --json isDraft,tagName --jq '.isDraft' 2>/dev/null) && [[ "$existing" == false ]]; then
  actual_sha=$(gh api "repos/$GITHUB_REPOSITORY/commits/$TAG" --jq .sha)
  [[ "$actual_sha" == "$GITHUB_SHA" ]]
  echo "The release $TAG already exists."
  exit 0
fi

refs=()
for architecture in amd64 arm64; do
  docker load --input "$artifacts/MangaOrganizer-docker-$architecture.tar.gz"
  arch_ref="$IMAGE:$TAG-$architecture"
  docker tag "$IMAGE:$TAG" "$arch_ref"
  docker push "$arch_ref"
  digest_ref=$(docker image inspect --format '{{index .RepoDigests 0}}' "$arch_ref")
  refs+=("$digest_ref")
done
docker buildx imagetools create --tag "$IMAGE:$TAG" "${refs[@]}"
manifest=$(docker buildx imagetools inspect "$IMAGE:$TAG" --format '{{json .Manifest}}')
digest=$(jq -er '
  select(([.manifests[].platform | select(.os == "linux") | .architecture] | sort) == ["amd64", "arm64"])
  | .digest | select(test("^sha256:[a-f0-9]{64}$"))' <<<"$manifest")

python packaging/docker/bundle.py "$artifacts" "$IMAGE:$TAG@$digest" "$IMAGE:$TAG" "$GITHUB_SERVER_URL/$GITHUB_REPOSITORY"
jq -n --arg image "$IMAGE:$TAG@$digest" '{image: $image}' > "$artifacts/MangaOrganizer-release.json"
cp docs/INSTALL.md "$artifacts/INSTALL.md"
( cd "$artifacts" && sha256sum -- *.zip *.tar.gz *.exe *.xml MangaOrganizer-release.json INSTALL.md > SHA256SUMS.txt )

if [[ "${existing:-}" != true ]]; then
  notes=$(mktemp)
  trap 'rm -f "$notes"' EXIT
  title="Manga Organizer $TAG"
  flags=()
  repo_url="$GITHUB_SERVER_URL/$GITHUB_REPOSITORY"
  if [[ "$RELEASE_PRERELEASE" == true ]]; then
    flags+=(--prerelease)
    when=$(date -u -d "$RELEASE_MERGED" '+%Y-%m-%d %H:%M:%S UTC')
    title="Manga Organizer · $when · PR #$RELEASE_PR"
    pull=$(gh api "repos/$GITHUB_REPOSITORY/pulls/$RELEASE_PR")
    jq -r --arg when "$when" '
      "**Development build** · merged " + $when + "\n\n## Included change\n\n" +
      "[" + .title + " (#" + (.number|tostring) + ")](" + .html_url + ")" +
      (if (.body // "" | length) > 0 then "\n\n" + .body else "" end)' <<<"$pull" > "$notes"
    previous=$(git describe --tags --match 'v[0-9]*' --exclude "$TAG" --abbrev=0 "$GITHUB_SHA" 2>/dev/null || true)
  else
    printf '**Stable release** · %s\n' "$TAG" > "$notes"
    previous=$(git tag --merged "$GITHUB_SHA" | awk -v current="$TAG" '
      /^v[0-9]+\.[0-9]+\.[0-9]+$/ && $0 != current' | sort -V | tail -n 1)
    if [[ -n "$previous" ]]; then
      printf '\n[Changes since %s](%s/compare/%s...%s)\n' "$previous" "$repo_url" "$previous" "$GITHUB_SHA" >> "$notes"
    fi
  fi
  cat >> "$notes" <<EOF

## Install or update

- Windows x64: run \`MangaOrganizer-Setup-win-x64.exe\`. Existing installations can also check for updates from Settings.
- Linux: use the self-contained archive for x64 or ARM64.
- Docker and Unraid: use the bundle, template, or pinned image in the assets.
- Keep the existing application data directory when upgrading. Verify manually downloaded assets with \`SHA256SUMS.txt\`.

[Install guide]($repo_url/blob/$GITHUB_SHA/docs/INSTALL.md) · [Source commit]($repo_url/commit/$GITHUB_SHA)
EOF
  if [[ -n "$previous" ]]; then
    flags+=(--notes-start-tag "$previous")
  fi
  gh release create "$TAG" --target "$GITHUB_SHA" --draft "${flags[@]}" \
    --title "$title" --generate-notes --notes-file "$notes"
fi
gh release upload "$TAG" "$artifacts"/* --clobber
if [[ "$RELEASE_PRERELEASE" == true ]]; then
  gh release edit "$TAG" --draft=false --prerelease --latest=false
else
  gh release edit "$TAG" --draft=false --prerelease=false
fi
