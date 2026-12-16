#!/usr/bin/env bash
# Offline only. Produce a private first-boot data fixture, never apply it.
set -euo pipefail
[[ ( ( $# == 1 || $# == 3 ) && $1 == opennexus-lab ) ||
   ( $# == 4 && $1 == opennexus-staging && $4 == /* ) ]] || exit 2
if [[ $# -ge 3 ]]; then
    release=$2
    bash "$(dirname "$0")/release.sh" verify "$release" "$3" >&2
    tag=$(awk '$1 == "image" {print $2; exit}' "$release/release.txt")
    [[ $tag =~ ^localhost/opennexus/api:([0-9a-f]{40}-[0-9a-f]{40})$ ]]
    pair=${BASH_REMATCH[1]}
fi
cd "$(dirname "$0")"
edge=$PWD/../ci/edge
umask 077
work=$(mktemp -d /tmp/opennexus-lab.XXXXXXXXXX)
cleanup() {
    if [[ $? != 0 ]]; then rm -rf "$work"; else rm -rf "$work/base" "$work/lab"; fi
}
trap cleanup EXIT
cp -R base lab "$work/"
cd "$work/lab"
# Use env files so generated passwords have no trailing newline.
pg=$(openssl rand -hex 24)
mq=$(openssl rand -hex 24)
printf 'POSTGRES_PASSWORD=%s\n' "$pg" > pg.env
printf 'RABBITMQ_DEFAULT_USER=lab\nRABBITMQ_DEFAULT_PASS=%s\n' "$mq" > mq.env
cat >> kustomization.yaml <<'YAML'
secretGenerator:
  - name: postgres-bootstrap
    envs: [pg.env]
  - name: broker-bootstrap
    envs: [mq.env]
YAML
if [[ $# -ge 3 ]]; then
    if [[ $1 == opennexus-lab ]]; then
        origin=https://opennexus.invalid
    else
        # Offline preview only. The edge supplies the public leaf, never its key.
        origin=$(cat "$4/origin")
        [[ $origin =~ ^https://([0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}):([1-9][0-9]{3,4})$ ]]
        ip=${BASH_REMATCH[1]}
        port=${BASH_REMATCH[2]}
        (( port >= 1024 && port <= 65535 ))
        cp "$4/ca-bundle.crt" .
        openssl verify -purpose sslserver -verify_ip "$ip" -CAfile ca-bundle.crt "$4/edge.crt" >&2
        [[ $(stat -c %a "$4/webhook.pfx") == 600 ]]
        openssl pkcs12 -in "$4/webhook.pfx" -passin pass: -clcerts -nokeys -out webhook.crt
        openssl verify -CAfile ca-bundle.crt webhook.crt >&2
        openssl pkcs12 -in "$4/webhook.pfx" -passin pass: -nocerts -nodes | openssl pkey -pubout > key.pub
        openssl x509 -in webhook.crt -pubkey -noout | cmp - key.pub
        thumb=$(openssl x509 -in webhook.crt -fingerprint -sha1 -noout | cut -d= -f2 | tr -d :)
        cp "$4/webhook.pfx" "$thumb.pfx"
        sed -i 's/^namespace: opennexus-lab$/namespace: opennexus-staging/;s/count: 1/count: 0/' kustomization.yaml
    fi
    jq --arg origin "$origin" '.clients[0] += {redirectUris: [($origin + "/callback")], webOrigins: [$origin]} |
        .clients[0].attributes["post.logout.redirect.uris"] = ($origin + "/customers")' realm.json > opennexus-realm.json
    echo '{"enabled":true,"realm":"opennexus","clientId":"web"}' > staging.json
    for role in migrator setup runtime identity; do
        pw=$(openssl rand -hex 24)
        printf "CREATE ROLE %s LOGIN PASSWORD '%s';\n" "$role" "$pw" >> "$work/first.sql"
        case "$role" in
            migrator) printf 'password=%s\n' "$pw" > migration.env ;;
            identity) printf 'KC_DB_USERNAME=identity\nKC_DB_PASSWORD=%s\n' "$pw" > identity.env ;;
            setup|runtime)
                printf 'ConnectionStrings__Postgres=Host=postgres;Database=opennexus;Username=%s;Password=%s\n' "$role" "$pw" > "$role.env"
                amqp=$(openssl rand -hex 24)
                printf 'ConnectionStrings__RabbitMq=amqp://%s:%s@broker:5672/opennexus\n' "$role" "$amqp" >> "$role.env"
                printf '%s\n' "$amqp" > "$work/$role.password"
                ;;
        esac
    done
    cat >> "$work/first.sql" <<'SQL'
CREATE DATABASE opennexus OWNER migrator;
CREATE DATABASE identity OWNER identity;
REVOKE ALL ON DATABASE identity, opennexus FROM PUBLIC;
GRANT CONNECT ON DATABASE opennexus TO setup, runtime;
GRANT CREATE ON DATABASE opennexus TO setup;
\connect opennexus
CREATE SCHEMA wolverine AUTHORIZATION setup;
SQL
    if [[ $1 == opennexus-lab ]]; then
        openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=lab.invalid \
            -keyout key -out ca-bundle.crt 2>/dev/null
        thumb=$(openssl x509 -in ca-bundle.crt -fingerprint -sha1 -noout | cut -d= -f2 | tr -d :)
        openssl pkcs12 -export -inkey key -in ca-bundle.crt -passout pass: -out "$thumb.pfx"
    fi
    cp "$release"/sql/{migrate.sql,revision,SHA256SUMS} .
    hash=$(awk '$2 == "sql/migrate.sql" {print $1}' "$release/release.txt")
    [[ $hash =~ ^[a-f0-9]{64}$ ]]
    printf '%s  migrate.sql\n' "$hash" | sha256sum -c - >&2
    sed -i "s/newName: opennexus-api$/newName: localhost\\/opennexus\\/api/; s/newTag: lab$/newTag: $pair/" kustomization.yaml
    sed -i "/^replicas:/i\  - name: localhost/opennexus/web\n    newTag: $pair\n  - name: localhost/opennexus/keycloak\n    newName: quay.io/keycloak/keycloak\n    newTag: 26.4.7" kustomization.yaml
    cat >> kustomization.yaml <<YAML
  - name: migration-database
    envs: [migration.env]
  - name: api-setup
    envs: [setup.env]
  - name: identity-database
    envs: [identity.env]
  - name: api-runtime
    envs: [runtime.env]
  - name: webhook-certificate
    files: [$thumb.pfx]
generatorOptions:
  immutable: true
configMapGenerator:
  - name: web-settings
    files: [staging.json]
  - name: identity-settings
    literals: [public-url=$origin/auth]
    files: [opennexus-realm.json]
  - name: api-trust
    files: [ca-bundle.crt]
  - name: api-settings
    literals:
      - Authentication__Schemes__Bearer__Authority=$origin/auth/realms/opennexus
      - Authentication__Schemes__Bearer__Audience=opennexus-api
      - Authentication__Schemes__Bearer__ValidAudience=opennexus-api
      - Webhooks__KeyEncryptionCertificateThumbprint=$thumb
  - name: reviewed-sql
    files: [migrate.sql, revision, SHA256SUMS]
  - name: release-settings
    literals: [sql-sha256=$hash]
patches:
  - path: identity-patch.yaml
YAML
fi
if [[ $1 == opennexus-lab && $# == 3 && -n ${WEB_LAB:-} ]]; then
    [[ ${GITHUB_ACTIONS:-} == true && ${LAB_RUNNER:-} == github-hosted && $WEB_LAB =~ ^/tmp/web-staging\.[a-zA-Z0-9]+$ ]]
    . "$edge/overlay.sh"
fi
KUBECONFIG=/dev/null kubectl kustomize . > "$work/private.yaml"
echo "$work/private.yaml"
