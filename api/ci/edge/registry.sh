# A real, disposable registry on runner loopback. Never use a package token here.
registry_id=$(docker run -d -p 127.0.0.1::5000 registry:2.8.3@sha256:a3d8aaa63ed8681a604f1dea0aa03f100d5895b6a58ace528858a7b332415373)
export LAB_REGISTRY
LAB_REGISTRY=$(docker port "$registry_id" 5000/tcp)
[[ $LAB_REGISTRY =~ ^127\.0\.0\.1:[0-9]+$ ]]
curl -q --noproxy '*' --retry 5 --retry-connrefused -fsS "http://$LAB_REGISTRY/v2/" >/dev/null
public=$RUNNER_TEMP/ghcr
mkdir "$public" "$work/schema"
for name in web api; do
    src=$work/pair/web.tar
    if [[ $name == api ]]; then
        # Keep the reviewed runtime unchanged. Only schema and the pair binding enter the final layer.
        tag=$(awk '$1=="image" && $2 ~ /opennexus\/api:/ {print $2}' "$work/pair/release.txt")
        cp "$work/pair/sql/migrate.sql" "$work/schema/"
        awk '/^api / {a=$2} /^web / {print a, $2, web}' web="$pin" "$work/pair/release.txt" > "$work/schema/pair"
        printf 'FROM %s\nCOPY --chmod=0444 migrate.sql pair /opennexus/\n' "$tag" |
            docker build --provenance=false -t localhost/opennexus/schema:lab -f - "$work/schema"
        src=$work/api-schema.tar
        docker save -o "$src" localhost/opennexus/schema:lab
    fi
    ref=docker://$LAB_REGISTRY/szydlaczek/opennexus-$name
    skopeo copy --format v2s2 --dest-tls-verify=false --digestfile "$work/pin" "docker-archive:$src" "$ref:lab"
    pin=$(cut -d: -f2 "$work/pin")
    [[ $pin =~ ^[a-f0-9]{64}$ ]]
    skopeo copy --preserve-digests --src-no-creds --src-tls-verify=false "$ref@sha256:$pin" "dir:$public/$name"
    echo "$pin  $name/manifest.json" >> "$public/digests"
done
(cd "$public" && sha256sum -c digests)
python3 ci/edge/audit-images.py "$public"
