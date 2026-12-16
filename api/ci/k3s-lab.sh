#!/usr/bin/env bash
# Disposable GitHub-hosted Linux runner only. Never accept an existing cluster.
set -euo pipefail
[[ ${GITHUB_ACTIONS:-} == true && ${LAB_RUNNER:-} == github-hosted && ${RUNNER_OS:-} == Linux ]] || exit 1
[[ $# == 2 && $1 == --approve-lab-migrate && $2 == --approve-lab-setup ]] || exit 1
umask 077
lab=opennexus-lab
work=$(mktemp -d)
export KUBECONFIG="$work/config" DOCKER_CONFIG="$work/docker" PATH="$work:$PATH"
unset DOCKER_CONTEXT DOCKER_HOST
mkdir "$DOCKER_CONFIG"
creating=false
fixture=''
cleanup() {
    if $creating; then k3d cluster delete "$lab" || true; fi
    if [[ -n ${fixture:-} ]]; then rm -f "$fixture" "$(dirname "$fixture")/first.sql"; rmdir "$(dirname "$fixture")"; fi
    rm -rf "$work"
}
trap cleanup EXIT
trap 'exit 1' INT TERM

# Official release checksums for Linux amd64, pinned independently of downloads.
curl -fsSL --max-time 60 https://github.com/k3d-io/k3d/releases/download/v5.9.0/k3d-linux-amd64 -o "$work/k3d"
curl -fsSL --max-time 60 https://dl.k8s.io/release/v1.37.3/bin/linux/amd64/kubectl -o "$work/kubectl"
(cd "$work" && sha256sum -c - <<'SUMS'
06d8f25bc3a971c4eb29e0ff08429b180402db0f4dec838c9eac427e296800a0  k3d
9a1b55af2795b25dd288dbef62387db9b5530087ab918d28c6ad067f2e3cb07c  kubectl
SUMS
)
chmod 700 "$work/k3d" "$work/kubectl"
# Only the disposable rehearsal trusts its own freshly built manifest.
bash staging/release.sh build "$work/pair"
digest=$(sha256sum "$work/pair/release.txt" | cut -d' ' -f1)
fixture=$(bash staging/render-lab.sh "$lab" "$work/pair" "$digest")
node=rancher/k3s:v1.37.3-k3s1
docker pull "$node" >/dev/null
docker image inspect "$node" --format '{{range .RepoDigests}}{{println .}}{{end}}' |
    grep -Fx 'rancher/k3s@sha256:80bfd663457d6bab8f12c97a6023bd681ceca2a3e9de8279e995665a33a2b956'
existing=$(docker ps -aq --filter "label=k3d.cluster=$lab")
[[ -z $existing ]]
creating=true
k3d cluster create "$lab" --image "$node" --servers-memory 4g --timeout 120s \
    --no-lb --api-port 127.0.0.1:6550 --kubeconfig-update-default=false --kubeconfig-switch-context=false \
    --k3s-arg '--disable=traefik,servicelb,metrics-server@server:0'
[[ $(docker port "k3d-$lab-server-0" 6443/tcp) == 127.0.0.1:6550 ]]
k3d kubeconfig get "$lab" > "$KUBECONFIG"
[[ $(kubectl config current-context) == "k3d-$lab" ]]
[[ $(kubectl config view --minify -o jsonpath='{.clusters[0].cluster.server}') == https://127.0.0.1:6550 ]]
k() { kubectl --kubeconfig "$KUBECONFIG" --context "k3d-$lab" --namespace "$lab" "$@"; }

pg=postgres:17-alpine
mq=rabbitmq:4-management-alpine
docker pull "$pg" >/dev/null
docker pull "$mq" >/dev/null
k3d image import --mode direct -c "$lab" "$pg" "$mq"
docker exec -i "k3d-$lab-server-0" ctr -n k8s.io images import - < "$work/pair/api.tar"
existing=$(k get namespace "$lab" --ignore-not-found -o name)
[[ -z $existing ]]
# Never emit the Secret-bearing manifest, including validation error snippets.
k create -f "$fixture" >/dev/null 2>&1 || { echo 'Lab resource creation failed'; exit 1; }
rm -f "$fixture"
for app in postgres broker; do
    k rollout status "deployment/$app" --timeout=150s || { k get pods,pvc; exit 1; }
done

storage() {
    local app=$1
    k get pvc "$app-data" -o json | jq -er '
        select(.status.phase == "Bound" and .status.accessModes == ["ReadWriteOnce"]) |
        .metadata.uid + "/" + .spec.volumeName'
}
pg_sql() { k exec deployment/postgres -- psql -XAtq -U postgres -v ON_ERROR_STOP=1 -c "$1"; }
check_files() {
    [[ $(k get pod -l app=postgres -o jsonpath='{.items[0].spec.securityContext.fsGroup}') == 70 ]]
    [[ $(k get pod -l app=broker -o jsonpath='{.items[0].spec.securityContext.fsGroup}') == 101 ]]
    k exec deployment/postgres -- sh -ec 'id; stat -c "%n %u:%g:%a" /var/lib/postgresql/data'
    k exec deployment/broker -- sh -ec 'id; stat -c "%n %u:%g:%a" /var/lib/rabbitmq'
    k exec deployment/postgres -- sh -ec 'test "$(stat -c %u:%g:%a "$PGDATA")" = 70:70:700'
    k exec deployment/broker -- sh -ec 'test "$(stat -c %u:%g:%a /var/lib/rabbitmq/.erlang.cookie)" = 100:101:400'
}
check_files
pg_sql 'CREATE TABLE lab_probe(id integer); INSERT INTO lab_probe VALUES (42)'
k exec deployment/broker -- rabbitmqctl -q add_vhost lab-probe
for app in postgres broker; do
    bound=$(storage "$app")
    old=$(k get pod -l "app=$app" -o jsonpath='{.items[0].metadata.uid}')
    k delete pod -l "app=$app" --timeout=60s
    k rollout status "deployment/$app" --timeout=120s
    k wait --for=condition=Ready pod -l "app=$app" --timeout=90s
    new=$(k get pod -l "app=$app" -o jsonpath='{.items[0].metadata.uid}')
    [[ -n $new && $new != "$old" ]]
    [[ $(storage "$app") == "$bound" ]]
    echo "$app replacement uses the original bound RWO claim and volume"
done
check_files
[[ $(pg_sql 'SELECT id FROM lab_probe') == 42 ]]
k exec deployment/broker -- rabbitmqctl -q list_vhosts name | grep -Fx lab-probe
echo 'PostgreSQL row, RabbitMQ vhost and file ownership verified after replacement'

# Same image for both probes. The setup label has DNS and data access.
for label in setup blocked; do
    k create -f - <<EOF_POD
apiVersion: v1
kind: Pod
metadata: {name: probe-$label, labels: {app: $label}}
spec:
  automountServiceAccountToken: false
  restartPolicy: Never
  activeDeadlineSeconds: 120
  containers:
    - name: client
      image: $pg
      imagePullPolicy: Never
      command: ["sleep", "120"]
      resources: {limits: {cpu: 100m, memory: 64Mi}}
      securityContext:
        runAsUser: 70
        runAsNonRoot: true
        allowPrivilegeEscalation: false
        capabilities: {drop: [ALL]}
        seccompProfile: {type: RuntimeDefault}
EOF_POD
done
k wait --for=condition=Ready pod/probe-setup pod/probe-blocked --timeout=45s
for app in postgres broker; do
    ip=$(k get service "$app" -o jsonpath='{.spec.clusterIP}')
    port=$(k get service "$app" -o jsonpath='{.spec.ports[0].port}')
    k exec probe-setup -- getent hosts "$app" | awk '{print $1}' | grep -Fxq "$ip"
    k exec probe-setup -- timeout 5 bash -c 'exec 3<>"/dev/tcp/$1/$2"' _ "$app" "$port"
    # Use the numeric ClusterIP so failed name resolution cannot explain denial.
    k exec probe-blocked -- bash -ec '
        command -v timeout >/dev/null
        if timeout 4 bash -c "exec 3<>/dev/tcp/$1/$2" 2>/dev/null; then exit 1
        else case $? in 1|143) ;; *) exit 1 ;; esac; fi
    ' _ "$ip" "$port"
    echo "$app resolved and reachable from setup, blocked by IP from unrelated client"
done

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
app_sql() { k exec deployment/postgres -- psql -XAtq -U migrator -d opennexus -v ON_ERROR_STOP=1 -c "$1"; }
run_job migrate
[[ $(app_sql "SELECT count(*) FROM information_schema.tables WHERE table_name='__EFMigrationsHistory'") == 8 ]]
echo 'Eight EF histories verified'
run_job setup
[[ $(app_sql "SELECT to_regclass('wolverine.wolverine_outgoing_envelopes') IS NOT NULL") == t ]]
k exec deployment/broker -- rabbitmqctl -q list_queues name durable | awk '$1=="opennexus.changes.v1" && $2=="true" {found=1} END {exit !found}'
echo 'Wolverine storage and durable RabbitMQ queue verified'
