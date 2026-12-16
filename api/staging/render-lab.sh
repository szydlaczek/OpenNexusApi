#!/usr/bin/env bash
# Offline only. Produce a private first-boot data fixture, never apply it.
set -euo pipefail
[[ $# == 1 && $1 == opennexus-lab ]] || { echo "Expected explicit namespace opennexus-lab" >&2; exit 1; }
cd "$(dirname "$0")"
umask 077
work=$(mktemp -d /tmp/opennexus-lab.XXXXXXXXXX)
trap 'rm -rf "$work/base" "$work/lab"' EXIT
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
KUBECONFIG=/dev/null kubectl kustomize . > "$work/private.yaml"
echo "$work/private.yaml"
