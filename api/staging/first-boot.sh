#!/usr/bin/env bash
# Offline by default. A verified package is input, never built on this host.
set -euo pipefail
umask 077
[[ $# == 3 || $# == 4 || $# == 8 ]] || exit 2
lab=$1
[[ $lab == opennexus-lab || $lab == opennexus-staging ]] || exit 2
for tool in kubectl openssl jq sha256sum tar curl cmp; do command -v "$tool" >/dev/null; done
[[ $(uname -sm) == "Linux x86_64" ]]
cd "$(dirname "$0")/.."
if [[ $lab == opennexus-staging ]]; then
    [[ $# == 4 ]] || { echo 'Staging execution locked pending private overlay review' >&2; exit 1; }
    fixture=$(bash staging/render-lab.sh "$lab" "$2" "$3" "$4")
    [[ $fixture =~ ^/tmp/opennexus-lab\.[a-zA-Z0-9]+/private.yaml$ ]]
    rm -rf "$(dirname "$fixture")"
    echo 'Offline staging render passed. Listener and cluster not contacted.'
    exit 0
fi
[[ $# == 3 || ( $# == 8 && -n ${WEB_LAB:-} ) ]] || exit 2
fixture=$(bash staging/render-lab.sh "$lab" "$2" "$3")
[[ $fixture =~ ^/tmp/opennexus-lab\.[a-zA-Z0-9]+/private.yaml$ ]]
private=$(dirname "$fixture")
trap 'rm -rf "$private"' EXIT
if [[ $# == 3 ]]; then echo 'Offline lab render verified'; exit 0; fi
[[ $4 == /* && -f $4 && $5 == k3d-opennexus-lab && $6 == --fresh-backup-approved &&
   $7 == --approve-lab-migrate && $8 == --approve-lab-setup ]] || exit 2
[[ ${LAB_RUNNER:-} == github-hosted && ${GITHUB_ACTIONS:-} == true ]]
export KUBECONFIG=$4
k() { kubectl --kubeconfig "$KUBECONFIG" --context "k3d-$lab" --namespace "$lab" "$@"; }
[[ $(k config view --minify -o jsonpath='{.clusters[0].cluster.server}') == https://127.0.0.1:6550 ]]
existing=$(k get namespace "$lab" --ignore-not-found -o name)
[[ -z $existing ]]
# Never emit the Secret-bearing manifest, including validation error snippets.
k create -f "$fixture" >/dev/null 2>&1 || { echo 'Lab resource creation failed'; exit 1; }
rm -f "$fixture"
for app in postgres broker; do
    k rollout status "deployment/$app" --timeout=150s || { k get pods,pvc; exit 1; }
done

. ci/storage-probes.sh

# A fresh lab only. No ALTER, DROP, upsert, automatic replay or Job retries.
for job in migrate setup; do
    [[ $(k get job "$job" -o jsonpath='{.spec.suspend}') == true ]]
done
k exec -i deployment/postgres -- psql -Xq -v ON_ERROR_STOP=1 -U postgres \
    < "$(dirname "$fixture")/first.sql" >/dev/null 2>&1 || { echo 'First database creation failed'; exit 1; }

run_job() {
    k patch job "$1" --type=json -p='[{"op":"test","path":"/spec/suspend","value":true},{"op":"replace","path":"/spec/suspend","value":false}]'
    # Emit only fixed failure categories, never workload logs or private inputs.
    for attempt in {1..60}; do
        state=$(k get job "$1" -o jsonpath='{.status.conditions[?(@.status=="True")].type}')
        if [[ $state == *Complete* ]]; then echo "$1 completed"; return 0; fi
        if [[ $state == *Failed* ]]; then break; fi
        sleep 2
    done
    k get pods,pvc
    k get pod -l "job-name=$1" -o jsonpath='{.items[*].status.containerStatuses[*].state.terminated.exitCode}{"\n"}'
    k logs "job/$1" 2>/dev/null | awk '
        /migrate.sql: OK/ {print "SQL_CHECKSUM_OK"}
        /FAILED|checksum/ {print "CHECKSUM_FAILURE"}
        /Permission denied/ {print "FILE_ACCESS"}
        /password authentication failed/ {print "DATABASE_AUTH"}
        /could not translate|Name or service|Temporary failure/ {print "DNS_FAILURE"}
        /connection to server|Connection refused/ {print "CONNECTION_FAILURE"}
        /ERROR:/ {print "SQL_ERROR"}
        /certificate|Certificate/ {print "CERTIFICATE"}
        /RabbitMQ/ {print "BROKER"}
        /Npgsql/ {print "POSTGRES"}
    ' | sort -u
    return 1
}
app_sql() { k exec deployment/postgres -- psql -XAtq -U "$1" -d opennexus -v ON_ERROR_STOP=1 -c "$2"; }
broker() { k exec deployment/broker -- rabbitmqctl -q "$@"; }
broker add_vhost opennexus
for role in setup runtime; do
    k exec -i deployment/broker -- rabbitmqctl -q add_user "$role" < "$private/$role.password" >/dev/null 2>&1
done
broker set_permissions -p opennexus setup '.*' '.*' '.*'
broker set_permissions -p opennexus runtime '^$' '.*' '.*'
run_job migrate
[[ $(app_sql migrator "SELECT count(*) FROM information_schema.tables WHERE table_name='__EFMigrationsHistory'") == 8 ]]
echo 'Eight EF histories verified'
run_job setup
[[ $(app_sql setup "SELECT to_regclass('wolverine.wolverine_outgoing_envelopes') IS NOT NULL") == t ]]
k exec deployment/broker -- rabbitmqctl -q list_queues -p opennexus name durable | awk '$1=="opennexus.changes.v1" && $2=="true" {found=1} END {exit !found}'
echo 'Wolverine storage and durable RabbitMQ queue verified'

k exec -i deployment/postgres -- psql -Xq -v ON_ERROR_STOP=1 -U postgres -d opennexus <<'SQL'
REVOKE CREATE ON DATABASE opennexus FROM setup;
DO $$
DECLARE s text;
BEGIN
  FOREACH s IN ARRAY ARRAY['activities','audit','contacts','customers','directory','integrations','messaging','metadata','sales','wolverine'] LOOP
    EXECUTE format('GRANT USAGE ON SCHEMA %I TO runtime', s);
    EXECUTE format('GRANT SELECT,INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA %I TO runtime', s);
    EXECUTE format('GRANT USAGE,SELECT ON ALL SEQUENCES IN SCHEMA %I TO runtime', s);
  END LOOP;
END $$;
SQL
for app in identity api web; do
    k scale deployment/"$app" --current-replicas=0 --replicas=1
    if ! k rollout status deployment/"$app" --timeout=180s; then
        k get pods
        k logs deployment/"$app" --tail=150 2>/dev/null | awk '
            /Permission denied|AccessDenied/ {print "FILE_ACCESS"}
            /OutOfMemory/ {print "MEMORY"}
            /password authentication failed/ {print "DATABASE_AUTH"}
            /permission denied for/ {print "DATABASE_ACCESS"}
            /RabbitMQ/ {print "BROKER"}
            /Npgsql|JDBC/ {print "DATABASE"}
            /import.*realm/ {print "REALM_IMPORT"}
        ' | sort -u
        exit 1
    fi
done

# Loopback through the API server. No public Service or external issuer call.
check() (
    app=$1
    kubectl --kubeconfig "$KUBECONFIG" --context "k3d-$lab" -n "$lab" port-forward \
        --address 127.0.0.1 "service/$app" :8080 >"$private/port" 2>&1 &
    pid=$!
    trap 'kill "$pid" 2>/dev/null || true; wait "$pid" || true' EXIT
    for attempt in {1..50}; do
        port=$(sed -n 's/^Forwarding from 127\.0\.0\.1:\([0-9]*\) .*/\1/p' "$private/port")
        [[ -z $port ]] || break
        sleep .2
    done
    [[ $port =~ ^[0-9]+$ ]]
    get() { curl -q --noproxy '*' -fsS --max-time 10 "http://127.0.0.1:$port/$1"; }
    case "$app" in
        identity)
            get auth/realms/web/.well-known/openid-configuration |
                jq -e '.issuer == "https://127.0.0.1:18443/auth/realms/web"' >/dev/null ;;
        api)
            get health/live >/dev/null
            get health/ready >/dev/null
            [[ $(curl -q --noproxy '*' -sS --max-time 10 -o /dev/null -w '%{http_code}' "http://127.0.0.1:$port/api/modules") == 401 ]] ;;
        web)
            get staging.json | jq -e '. == {enabled:true,realm:"web",clientId:"web"}' >/dev/null
            get '' | grep 'main-.*\.js' >/dev/null ;;
    esac
    echo "$app private HTTP checks passed"
)
for app in identity api web; do
    : > "$private/port"
    check "$app"
done

bash ci/edge/check.sh
