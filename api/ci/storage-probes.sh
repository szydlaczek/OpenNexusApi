# Sourced only in the disposable lab.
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
pg=$(k get deployment postgres -o jsonpath='{.spec.template.spec.containers[0].image}')
[[ $pg == postgres@sha256:* ]]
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
      imagePullPolicy: IfNotPresent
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
