#!/usr/bin/env bash
set -euo pipefail
[[ $GITHUB_EVENT_NAME == workflow_dispatch && $GITHUB_REF == refs/heads/main &&
   $GITHUB_REPOSITORY == szydlaczek/OpenNexusApi && $GITHUB_ACTOR == szydlaczek ]]
cd "$RUNNER_TEMP/ghcr"
sha256sum -c digests
auth=$(mktemp -d)
trap 'rm -rf "$auth"' EXIT
printf '%s' "$PACKAGE_TOKEN" | skopeo login --authfile "$auth/auth.json" -u "$GITHUB_ACTOR" --password-stdin ghcr.io
unset PACKAGE_TOKEN
for name in web api; do
    skopeo copy --preserve-digests --remove-signatures --dest-authfile "$auth/auth.json" --digestfile "$auth/result" \
        "dir:$name" "docker://ghcr.io/szydlaczek/opennexus-$name:$GITHUB_SHA-$GITHUB_RUN_ID-$GITHUB_RUN_ATTEMPT"
    [[ $(cat "$auth/result") == "sha256:$(sha256sum "$name/manifest.json" | cut -d' ' -f1)" ]]
done
cat digests >> "$GITHUB_STEP_SUMMARY"
