#!/usr/bin/env bash
# Offline only. Produce a private first-boot data fixture, never apply it.
set -euo pipefail
[[ ( $# == 1 || $# == 3 ) && $1 == opennexus-lab ]] || { echo "Expected explicit namespace opennexus-lab" >&2; exit 1; }
if [[ $# == 3 ]]; then
    release=$2
    bash "$(dirname "$0")/release.sh" verify "$release" "$3" >&2
    tag=$(awk '$1 == "image" {print $2; exit}' "$release/release.txt")
    [[ $tag =~ ^localhost/opennexus/api:([0-9a-f]{40}-[0-9a-f]{40})$ ]]
    pair=${BASH_REMATCH[1]}
fi
cd "$(dirname "$0")"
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
if [[ $# == 3 ]]; then
    # Only disposable data. Never reuse these identities or trust roots on staging.
    pw=$(openssl rand -hex 24)
    printf "CREATE ROLE migrator LOGIN PASSWORD '%s';\nCREATE DATABASE opennexus OWNER migrator;\n" "$pw" > "$work/first.sql"
    printf 'password=%s\n' "$pw" > migration.env
    printf 'ConnectionStrings__Postgres=Host=postgres;Database=opennexus;Username=migrator;Password=%s\n' "$pw" > setup.env
    printf 'ConnectionStrings__RabbitMq=amqp://lab:%s@broker:5672/\n' "$mq" >> setup.env
    openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=lab.invalid \
        -keyout key -out ca-bundle.crt 2>/dev/null
    thumb=$(openssl x509 -in ca-bundle.crt -fingerprint -sha1 -noout | cut -d= -f2 | tr -d :)
    openssl pkcs12 -export -inkey key -in ca-bundle.crt -passout pass: -out "$thumb.pfx"
    cp "$release"/sql/{migrate.sql,revision,SHA256SUMS} .
    hash=$(awk '$2 == "sql/migrate.sql" {print $1}' "$release/release.txt")
    [[ $hash =~ ^[a-f0-9]{64}$ ]]
    printf '%s  migrate.sql\n' "$hash" | sha256sum -c - >&2
    sed -i "s/newName: opennexus-api$/newName: localhost\\/opennexus\\/api/; s/newTag: lab$/newTag: $pair/" kustomization.yaml
    cat >> kustomization.yaml <<YAML
  - name: migration-database
    envs: [migration.env]
  - name: api-setup
    envs: [setup.env]
  - name: webhook-certificate
    files: [$thumb.pfx]
generatorOptions:
  immutable: true
configMapGenerator:
  - name: api-trust
    files: [ca-bundle.crt]
  - name: api-settings
    literals:
      - Authentication__Schemes__Bearer__Authority=https://issuer.invalid
      - Authentication__Schemes__Bearer__Audience=lab
      - Authentication__Schemes__Bearer__ValidAudience=lab
      - Webhooks__KeyEncryptionCertificateThumbprint=$thumb
  - name: reviewed-sql
    files: [migrate.sql, revision, SHA256SUMS]
  - name: release-settings
    literals: [sql-sha256=$hash]
YAML
fi
KUBECONFIG=/dev/null kubectl kustomize . > "$work/private.yaml"
echo "$work/private.yaml"
