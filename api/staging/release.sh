#!/usr/bin/env bash
# Linux amd64. Build in a fresh trusted environment, verify offline before import.
set -euo pipefail
umask 077
api=10990a4625fd62ab246544f359fdea4184650113
web=f3f42a2a23b3fb877eb775dcf9818035a6076de2
pair=$api-$web
out=${2:?Supply an absolute release directory}
[[ $out == /* ]]
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

source_tree() {
    local repo=$1 sha=$2
    git init -q "$work/$repo"
    (
        cd "$work/$repo"
        git fetch -q --depth=1 --no-tags "https://github.com/szydlaczek/$repo.git" "$sha"
        [[ $(git rev-parse FETCH_HEAD) == "$sha" ]]
        git checkout -q --detach "$sha"
    )
}

build() {
    [[ ! -e $out && ! -L $out && $(uname -m) == x86_64 ]]
    mkdir "$out"
    export GIT_TERMINAL_PROMPT=0 DOCKER_CONFIG="$work/docker"
    mkdir "$DOCKER_CONFIG"
    source_tree OpenNexusApi "$api"
    source_tree OpenNexusWeb "$web"
    (
        cd "$work/OpenNexusApi/api"
        dotnet restore OpenNexusApi.slnx
        dotnet tool restore
        bash staging/package-sql.sh "$out/sql"
        bash image/build.sh "localhost/opennexus/api:$pair"
    )
    (
        cd "$work/OpenNexusWeb"
        npm ci
        npm run build -- --configuration production
        docker build -t "localhost/opennexus/web:$pair" .
    )
    for name in api web; do
        tag=localhost/opennexus/$name:$pair
        [[ $(docker image inspect -f '{{.Os}}/{{.Architecture}}' "$tag") == linux/amd64 ]]
        docker save -o "$out/$name.tar" "$tag"
    done
}

manifest() (
    cd "$out"
    printf 'api %s\nweb %s\nplatform linux/amd64\n' "$api" "$web"
    for name in api web; do
        tag=localhost/opennexus/$name:$pair
        # Accept Docker archive and OCI-layout config paths. Never extract a tree.
        config=$(tar -xOf "$name.tar" manifest.json | jq -er --arg tag "$tag" '
            select(length == 1 and .[0].RepoTags == [$tag]) | .[0].Config')
        [[ $config =~ ^(blobs/sha256/[0-9a-f]{64}|[0-9a-f]{64}\.json)$ ]]
        id=$(tar -xOf "$name.tar" "$config" | sha256sum | cut -d' ' -f1)
        [[ $config == "blobs/sha256/$id" || $config == "$id.json" ]]
        printf 'image %s sha256:%s\n' "$tag" "$id"
    done
    printf '%s\n' "$api" | cmp - sql/revision
    (cd sql && sha256sum revision migrate.sql | cmp - SHA256SUMS)
    [[ $(wc -c < sql/migrate.sql) -gt 0 ]]
    [[ $(cat sql/{revision,migrate.sql,SHA256SUMS} | wc -c) -lt 1048576 ]]
    sha256sum api.tar web.tar sql/{revision,migrate.sql,SHA256SUMS}
)

case ${1:-} in
    build|fetch)
        if [[ $1 == fetch ]]; then
            [[ $# == 3 ]]
            . "$(dirname "$0")/registry.sh"
            fetch_pair "$3"
        else
            [[ $# == 2 ]]
            build
        fi
        manifest > "$work/release.txt"
        cp "$work/release.txt" "$out/release.txt"
        sha256sum "$out/release.txt"
        ;;
    verify)
        [[ $# == 3 && $3 =~ ^[a-f0-9]{64}$ ]]
        cd "$out"
        # Authenticate the file list and bytes before parsing archive metadata.
        for file in release.txt api.tar web.tar sql sql/{revision,migrate.sql,SHA256SUMS}; do
            [[ ! -L $file ]]
        done
        [[ $(find . -mindepth 1 -printf x) == xxxxxxx ]]
        printf '%s  release.txt\n' "$3" | sha256sum -c -
        sha256sum api.tar web.tar sql/{revision,migrate.sql,SHA256SUMS} | cmp - <(tail -5 release.txt)
        manifest > "$work/expected"
        cmp release.txt "$work/expected"
        echo 'Verified release pair and SQL'
        ;;
    *) exit 2 ;;
esac
