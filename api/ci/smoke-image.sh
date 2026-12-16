#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
image=${1:?Supply a local image tag}
work=$(mktemp -d)
name="opennexus-${work##*.}"
cleanup() {
    docker rm -fv "$name-api" "$name-setup" "$name-pg" "$name-mq" >/dev/null 2>&1 || true
    docker network rm "$name" >/dev/null 2>&1 || true
    rm -rf "$work"
}
trap cleanup EXIT

docker network create "$name" >/dev/null
docker run -d --name "$name-pg" --network "$name" --network-alias pg \
    -e POSTGRES_USER=smoke -e POSTGRES_PASSWORD=smoke postgres:17-alpine >/dev/null
docker run -d --name "$name-mq" --network "$name" --network-alias mq \
    -e RABBITMQ_DEFAULT_USER=smoke -e RABBITMQ_DEFAULT_PASS=smoke rabbitmq:4-management-alpine >/dev/null

# The host requires a trusted certificate with a private key in CurrentUser/My.
# Temporary test material stays under a private parent, outside the image context.
mkdir "$work/my"
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=smoke.invalid \
    -keyout "$work/key" -out "$work/cert" 2>/dev/null
thumb=$(openssl x509 -in "$work/cert" -fingerprint -sha1 -noout | cut -d= -f2 | tr -d :)
openssl pkcs12 -export -inkey "$work/key" -in "$work/cert" -passout pass: -out "$work/my/$thumb.pfx"
chmod 755 "$work/my"
chmod 444 "$work/cert" "$work/my/$thumb.pfx"
args=(--network "$name" -e ASPNETCORE_ENVIRONMENT=Staging
    -e 'ConnectionStrings__Postgres=Host=pg;Database=smoke;Username=smoke;Password=smoke'
    -e ConnectionStrings__RabbitMq=amqp://smoke:smoke@mq:5672/
    -e Authentication__Schemes__Bearer__Authority=https://issuer.invalid
    -e Authentication__Schemes__Bearer__Audience=smoke
    -v "$work/my:/home/app/.dotnet/corefx/cryptography/x509stores/my:ro"
    -v "$work/cert:/smoke.crt:ro" -e SSL_CERT_FILE=/smoke.crt
    -e Webhooks__KeyEncryptionCertificateThumbprint="$thumb"
    -e Webhooks__KeyRingPath=/keys --tmpfs /keys:uid=1654,gid=1654,mode=0700)

# Provision once, outside the API entrypoint. No host database or broker ports.
timeout 60 bash -c 'until docker exec "$1" pg_isready -h 127.0.0.1 -U smoke -q; do sleep 1; done' _ "$name-pg"
(
    # Generate SQL offline with Compose disabled.
    export ASPNETCORE_ENVIRONMENT=Development DOTNET_ENVIRONMENT=Development LocalInfrastructure__Enabled=false
    export ConnectionStrings__Postgres='Host=127.0.0.1;Port=1;Database=smoke;Username=smoke'
    export ConnectionStrings__RabbitMq='amqp://127.0.0.1:1/'
    for context in Operations Directory Customers Metadata Contacts Activities Sales Integrations; do
        project="src/Modules/$context"
        if [[ $context == Operations ]]; then project=src/Platform/OpenNexus.Platform.Persistence; fi
        dotnet ef migrations script --no-build --configuration Release --project "$project" \
            --startup-project src/Host/OpenNexusApi --context "${context}DbContext" --output "$work/$context.sql"
        docker exec -i "$name-pg" psql -Xq -v ON_ERROR_STOP=1 -U smoke -d smoke < "$work/$context.sql"
    done
)
timeout 60 bash -c 'until docker exec "$1" rabbitmq-diagnostics -q check_running; do sleep 2; done' _ "$name-mq"
docker run --rm --name "$name-setup" "${args[@]}" "$image" resources setup

docker run -d --name "$name-api" "${args[@]}" -p 127.0.0.1::8080 "$image" >/dev/null
base="http://$(docker port "$name-api" 8080/tcp)"
docker exec "$name-api" sh -ec 'test "$(id -u)" != 0 && test ! -e appsettings.Development.json && test ! -d /usr/share/dotnet/sdk'
for path in health/live health/ready api/modules; do
    expected=200
    if [[ $path == api/modules ]]; then expected=401; fi
    # Docker may accept the connection before Kestrel starts listening.
    for attempt in {1..30}; do
        status=$(curl -s --max-time 3 -o /dev/null -w '%{http_code}' "$base/$path") || status=000
        if [[ $status != 000 && $status != 503 ]]; then break; fi
        if [[ $(docker inspect -f '{{.State.Running}}' "$name-api") != true ]]; then
            docker logs --tail 30 "$name-api"
            exit 1
        fi
        sleep 1
    done
    echo "$path $status"
    [[ $status == "$expected" ]]
done
docker exec "$name-api" grep '^VmRSS:' /proc/1/status
