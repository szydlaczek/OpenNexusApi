#!/usr/bin/env bash
# Offline by default. A verified package is input, never built on this host.
set -euo pipefail
umask 077
[[ $# == 3 || $# == 4 || $# == 12 ]] || exit 2
lab=$1
[[ $lab == opennexus-lab || $lab == opennexus-staging ]] || exit 2
for tool in kubectl openssl jq sha256sum tar curl cmp; do command -v "$tool" >/dev/null; done
[[ $(uname -sm) == "Linux x86_64" ]]
cd "$(dirname "$0")/.."
if [[ $# -lt 12 ]]; then
    fixture=$(bash staging/render-lab.sh "$@")
    [[ $fixture =~ ^/tmp/opennexus-lab\.[a-zA-Z0-9]+/private.yaml$ ]]
    rm -rf "$(dirname "$fixture")"
    echo 'Offline preview only. No cluster contacted.'
    exit 0
fi
. staging/operator/preflight.sh
fixture=$(bash staging/render-lab.sh "$lab" "$2" "$3" "$inputs" --operator)
[[ $fixture =~ ^/tmp/opennexus-lab\.[a-zA-Z0-9]+/private.yaml$ ]]
scratch=$(dirname "$fixture")
trap 'rm -rf "$scratch"' EXIT
import_pair "$2"
mkdir -m 700 "$private"
echo reserved > "$private/phase"
cp -R "$scratch/." "$private/"
printf '%s\n' "$6" "$3" > "$private/target"
sync -f "$private"
k create namespace "$lab"
k create -f "$private/private.yaml" >/dev/null 2>&1 || { echo 'Resource creation failed'; exit 1; }
k scale deployment/postgres deployment/broker --current-replicas=0 --replicas=1
for app in postgres broker; do
    echo "Checking $app startup"
    k rollout status "deployment/$app" --timeout=150s || { k get pods,pvc; k get events -o custom-columns=REASON:.reason; exit 1; }
done

if $rehearsal; then . ci/storage-probes.sh; fi

# Fresh namespace only. No ALTER, DROP, upsert, automatic replay or Job retries.
for job in migrate setup; do
    [[ $(k get job "$job" -o jsonpath='{.spec.suspend}') == true ]]
done
k exec -i deployment/postgres -- psql -Xq -v ON_ERROR_STOP=1 -U postgres \
    < "$private/first.sql" >/dev/null 2>&1 || { echo 'First database creation failed'; exit 1; }

run_job() {
    echo "starting-$1" > "$private/phase"
    sync -f "$private"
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
k exec deployment/postgres -- pg_dump -U postgres -Fc -d opennexus > "$private/before.dump"
k exec -i deployment/postgres -- pg_restore -l < "$private/before.dump" >/dev/null
sync -f "$private"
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
for app in identity web api; do
    if [[ $app == api ]]; then . staging/operator/provision.sh; fi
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
    kubectl --kubeconfig "$KUBECONFIG" --context "$context" -n "$lab" port-forward \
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
            get auth/realms/opennexus/.well-known/openid-configuration |
                jq -e --arg issuer "https://$domain/auth/realms/opennexus" '.issuer == $issuer' >/dev/null ;;
        api)
            get health/live >/dev/null
            get health/ready >/dev/null
            [[ $(curl -q --noproxy '*' -sS --max-time 10 -o /dev/null -w '%{http_code}' "http://127.0.0.1:$port/api/modules") == 401 ]] ;;
        web)
            get staging.json | jq -e '. == {enabled:true,realm:"opennexus",clientId:"web"}' >/dev/null
            get '' | grep 'main-.*\.js' >/dev/null ;;
    esac
    echo "$app private HTTP checks passed"
)
for app in identity api web; do
    : > "$private/port"
    check "$app"
done

directory_check deployment/api denial
. staging/operator/backup.sh
activate_site
echo complete > "$private/phase"
sync -f "$private"
