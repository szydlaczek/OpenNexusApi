# Called by release.sh with the same source pins as the offline build.
fetch_pair() {
    local pin=$1 name dir config layer registry=ghcr.io/szydlaczek
    local flags=(--src-no-creds)
    [[ $pin =~ ^[0-9a-f]{64}$ && ! -e $out ]]
    if [[ ${GITHUB_ACTIONS:-} == true && ${LAB_RUNNER:-} == github-hosted &&
          ${LAB_REGISTRY:-} =~ ^127\.0\.0\.1:[0-9]+$ ]]; then
        registry=$LAB_REGISTRY/szydlaczek
        flags+=(--src-tls-verify=false)
    fi
    mkdir -m 700 "$out"
    mkdir "$out/sql"
    for name in api web; do
        dir=$work/$name
        skopeo copy "${flags[@]}" --preserve-digests \
            "docker://$registry/opennexus-$name@sha256:$pin" "dir:$dir"
        printf '%s  %s\n' "$pin" "$dir/manifest.json" | sha256sum -c -
        config=$(jq -er '.config.digest' "$dir/manifest.json")
        [[ $config =~ ^sha256:[a-f0-9]{64}$ ]]
        jq -e '.os=="linux" and .architecture=="amd64"' "$dir/${config#sha256:}" >/dev/null
        if [[ $name == api ]]; then
            layer=$(jq -er '.layers[-1].digest' "$dir/manifest.json")
            [[ $layer =~ ^sha256:[a-f0-9]{64}$ ]]
            layer=$dir/${layer#sha256:}
            # Read fixed regular members into fresh files. Never unpack an image tree.
            tar -xOf "$layer" opennexus/migrate.sql > "$out/sql/migrate.sql"
            echo 'f3c37483f29579e3383e7d1650e2dd8e96ae658df91668892b26bed0f2d1915f  migrate.sql' |
                (cd "$out/sql" && sha256sum -c -)
            pin=$(tar -xOf "$layer" opennexus/pair | awk -v a="$api" -v w="$web" '
                NR==1 && NF==3 && $1==a && $2==w {print $3}')
            [[ $pin =~ ^[0-9a-f]{64}$ ]]
            echo "$api" > "$out/sql/revision"
            (cd "$out/sql" && sha256sum revision migrate.sql > SHA256SUMS)
        fi
        skopeo copy "dir:$dir" "docker-archive:$out/$name.tar:localhost/opennexus/$name:$pair"
    done
}
