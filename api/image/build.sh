#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
tag=${1:?Supply a local image tag}
sdk=$(python3 -c 'import json; print(json.load(open("global.json"))["sdk"]["version"])')
[[ $(dotnet --version) == "$sdk" ]] || { echo "Use .NET SDK $sdk" >&2; exit 1; }

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
dotnet publish src/Host/OpenNexusApi -c Release --no-restore -p:UseAppHost=false -o "$work/out"
# Only runtime assemblies, their manifests and the base logging settings enter Docker.
mkdir -p "$work/context/runtime"
(
    cd "$work/out"
    find . -type f -name '*.dll' -exec cp --parents '{}' ../context/runtime/ \;
    cp OpenNexusApi.{deps,runtimeconfig}.json appsettings.json ../context/runtime/
    chmod -R a+rX ../context
)
docker build -f image/Dockerfile -t "$tag" "$work/context"
