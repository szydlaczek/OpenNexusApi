#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
image=${1:?Supply a local image tag}
# Refuse remote Docker engines. This rehearsal never uses a kubeconfig.
[[ -z ${DOCKER_HOST:-} || $DOCKER_HOST == unix://* ]] || exit 1
endpoint=$(docker context inspect --format '{{.Endpoints.docker.Host}}')
[[ $endpoint == unix://* ]] || { echo "Local Docker socket required" >&2; exit 1; }
work=$(mktemp -d)
name="opennexus-${work##*.}"
cleanup() {
    docker rm -fv "$name-api" "$name-setup" "$name-pg" "$name-mq" >/dev/null 2>&1 || true
    for volume in "${volumes[@]}"; do docker volume rm "$volume" >/dev/null || true; done
    docker network rm "$name" >/dev/null 2>&1 || true
    rm -rf "$work"
}
volumes=()
trap cleanup EXIT

bash staging/package-sql.sh "$work/sql"
(cd "$work/sql" && sha256sum -c SHA256SUMS)
test "$(cat "$work/sql/revision")" = "$(git rev-parse HEAD)"
docker network create "$name" >/dev/null
# Model an empty, group-writable volume root. Only initialize our new volumes once.
for group in 70 101 1654; do
    volume=$(docker volume create)
    volumes+=("$volume")
    docker run --rm --network none -v "$volume:/mount" --entrypoint sh postgres:17-alpine \
        -ec 'chgrp "$1" /mount; chmod 2770 /mount' _ "$group"
done
password=$(openssl rand -hex 24)
locked=(--cap-drop ALL --security-opt no-new-privileges)

start_data() {
    docker run -d --name "$name-pg" --network "$name" --network-alias postgres \
        "${locked[@]}" --user 70:70 -v "${volumes[0]}:/var/lib/postgresql/data" \
        -e PGDATA=/var/lib/postgresql/data/pgdata -e POSTGRES_PASSWORD="$password" postgres:17-alpine >/dev/null
    docker run -d --name "$name-mq" --network "$name" --hostname broker --network-alias broker \
        "${locked[@]}" --user 100:101 -v "${volumes[1]}:/var/lib/rabbitmq" -e RABBITMQ_NODENAME=rabbit@broker \
        -e RABBITMQ_DEFAULT_USER=smoke -e RABBITMQ_DEFAULT_PASS="$password" rabbitmq:4-management-alpine >/dev/null
    timeout 60 bash -c 'until docker exec "$1" pg_isready -h 127.0.0.1 -U postgres -q; do sleep 1; done' _ "$name-pg"
    timeout 90 bash -c 'until docker exec "$1" rabbitmq-diagnostics -q check_running; do sleep 2; done' _ "$name-mq"
    docker exec "$name-pg" sh -ec 'test "$(stat -c %u:%g:%a "$PGDATA")" = 70:70:700'
    docker exec "$name-mq" sh -ec 'test "$(stat -c %u:%g:%a /var/lib/rabbitmq/.erlang.cookie)" = 100:101:400'
}

# The host requires a trusted certificate with a private key in CurrentUser/My.
# Temporary test material stays under a private parent, outside the image context.
mkdir "$work/my"
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=smoke.invalid \
    -keyout "$work/key" -out "$work/cert" 2>/dev/null
thumb=$(openssl x509 -in "$work/cert" -fingerprint -sha1 -noout | cut -d= -f2 | tr -d :)
openssl pkcs12 -export -inkey "$work/key" -in "$work/cert" -passout pass: -out "$work/my/$thumb.pfx"
chmod 755 "$work/my"
chmod 444 "$work/cert" "$work/my/$thumb.pfx"
args=("${locked[@]}" --network "$name" -e ASPNETCORE_ENVIRONMENT=Staging
    -e "ConnectionStrings__Postgres=Host=postgres;Database=opennexus;Username=migrator;Password=$password"
    -e ConnectionStrings__RabbitMq="amqp://smoke:$password@broker:5672/"
    -e Authentication__Schemes__Bearer__Authority=https://issuer.invalid
    -e Authentication__Schemes__Bearer__Audience=smoke
    -v "$work/my:/home/app/.dotnet/corefx/cryptography/x509stores/my:ro"
    -v "$work/cert:/smoke.crt:ro" -e SSL_CERT_FILE=/smoke.crt
    -e Webhooks__KeyEncryptionCertificateThumbprint="$thumb"
    -e Webhooks__KeyRingPath=/keys -v "${volumes[2]}:/keys")

check_api() {
    docker run --pull=never -d --name "$name-api" "${args[@]}" -p 127.0.0.1::8080 "$image" >/dev/null
    base="http://$(docker port "$name-api" 8080/tcp)"
    docker exec "$name-api" sh -ec 'test "$(id -u)" = 1654 && test ! -e appsettings.Development.json && test ! -d /usr/share/dotnet/sdk'
    for path in health/live health/ready api/modules; do
        expected=200
        if [[ $path == api/modules ]]; then expected=401; fi
        # Docker may accept the connection before Kestrel starts listening.
        for attempt in {1..30}; do
            status=$(curl -s --max-time 3 -o /dev/null -w '%{http_code}' "$base/$path") || status=000
            if [[ $status != 000 && $status != 503 ]]; then break; fi
            if [[ $(docker inspect -f '{{.State.Running}}' "$name-api") != true ]]; then
            echo "API stopped before the HTTP checks completed" >&2
                exit 1
            fi
            sleep 1
        done
        echo "$path $status"
        [[ $status == "$expected" ]]
    done
    docker exec "$name-api" grep '^VmRSS:' /proc/1/status
}

sql() {
    docker exec -i "$name-pg" psql -XAtq -v ON_ERROR_STOP=1 -U migrator -d opennexus "$@"
}

# Only bootstrap the independent fixture on the first start. Recheck before replay.
for pass in 1 2; do
    start_data
    if [[ $pass == 1 ]]; then
        docker exec -i "$name-pg" psql -Xq -v ON_ERROR_STOP=1 -U postgres <<'SQL'
\getenv pw POSTGRES_PASSWORD
CREATE ROLE migrator LOGIN PASSWORD :'pw';
CREATE DATABASE opennexus OWNER migrator;
SQL
    else
        test "$(sql -c 'SELECT id FROM storage_probe')" = 1
        docker exec "$name-mq" rabbitmqctl -q list_queues name | grep -Fx opennexus.changes.v1
    fi
    sql < "$work/sql/migrate.sql"
    test "$(sql -c "SELECT count(*) FROM information_schema.tables WHERE table_name='__EFMigrationsHistory'")" = 8
    docker run --pull=never --rm --name "$name-setup" "${args[@]}" "$image" resources setup
    check_api
    docker exec "$name-api" sh -ec 'sha256sum /keys/key-*.xml' > "$work/keys-$pass"
    if [[ $pass == 1 ]]; then
        sql -c 'CREATE TABLE storage_probe(id int); INSERT INTO storage_probe VALUES (1)'
        docker stop "$name-api" >/dev/null
        docker stop "$name-pg" "$name-mq" >/dev/null
        docker rm -v "$name-api" "$name-pg" "$name-mq" >/dev/null
    else
        cmp -s "$work/keys-1" "$work/keys-2"
        test "$(sql -c 'SELECT id FROM storage_probe')" = 1
        echo 'Recreated containers retained PostgreSQL data, the durable queue and the API key ring.'
    fi
done
