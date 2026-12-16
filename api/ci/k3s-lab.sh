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
unset WEB_LAB
cleanup() {
    if [[ -n ${host_id:-} ]]; then docker rm -f "$host_id" >/dev/null || true; fi
    if $creating; then k3d cluster delete "$lab" || true; fi
    if [[ -n ${WEB_LAB:-} ]]; then rm -rf "$WEB_LAB"; fi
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
. ci/edge/delivery.sh
node=rancher/k3s:v1.37.3-k3s1
docker pull "$node" >/dev/null
docker image inspect "$node" --format '{{range .RepoDigests}}{{println .}}{{end}}' |
    grep -Fx 'rancher/k3s@sha256:80bfd663457d6bab8f12c97a6023bd681ceca2a3e9de8279e995665a33a2b956'
existing=$(docker ps -aq --filter "label=k3d.cluster=$lab")
[[ -z $existing ]]
creating=true
k3d cluster create "$lab" --image "$node" --servers-memory 3700m --timeout 120s \
    --no-lb --api-port 127.0.0.1:6550 --kubeconfig-update-default=false --kubeconfig-switch-context=false \
    --k3s-arg '--disable=traefik,servicelb,metrics-server@server:0'
[[ $(docker port "k3d-$lab-server-0" 6443/tcp) == 127.0.0.1:6550 ]]
k3d kubeconfig get "$lab" > "$KUBECONFIG"
[[ $(kubectl config current-context) == "k3d-$lab" ]]
[[ $(kubectl config view --minify -o jsonpath='{.clusters[0].cluster.server}') == https://127.0.0.1:6550 ]]

docker update --cpus=2 "k3d-$lab-server-0" >/dev/null
# k3d reports the node ready before k3s finishes installing its storage add-on.
kubectl wait --for=create storageclass/local-path --timeout=90s
kubectl wait --for=create deployment/local-path-provisioner -n kube-system --timeout=90s
kubectl rollout status deployment/local-path-provisioner -n kube-system --timeout=90s
. ci/edge/prepare.sh
. ci/edge/host.sh
target=$(kubectl get namespace kube-system -o jsonpath='{.metadata.uid}')
start=(bash staging/first-boot.sh opennexus-staging "$work/received" "$digest" "$WEB_LAB" --execute)
approvals=(--backup-approved --migrate --setup --create-owner --enable-crm-vhost --import-pair)
if "${start[@]}" 00000000-0000-0000-0000-000000000000 "${approvals[@]}" || "${start[@]}" "$target" --missing --migrate --setup --create-owner --enable-crm-vhost --import-pair; then exit 1; fi
state=$WEB_LAB/state
[[ ! -e $state ]]
# Simulate a crash at the migration boundary. State alone must prevent a restart.
mkdir "$state"
echo starting-migrate > "$state/phase"
if "${start[@]}" "$target" "${approvals[@]}"; then exit 1; else [[ $? == 3 ]]; fi
[[ $(ls -A "$state") == phase ]]
mv "$state" "$work/simulated"
# Confirm that a mismatched certificate never creates a namespace or credentials.
cp "$WEB_LAB/edge.crt" "$work/good.crt"
cat "$WEB_LAB/demo.crt" > "$WEB_LAB/edge.crt"
if "${start[@]}" "$target" "${approvals[@]}" >"$work/cert-check" 2>&1; then exit 1; fi
grep -F 'CRM certificate and key do not match' "$work/cert-check"
[[ ! -e $state && ! -e $WEB_LAB/host/conf.d/opennexus-staging.conf ]]
cat "$work/good.crt" > "$WEB_LAB/edge.crt"
"${start[@]}" "$target" "${approvals[@]}"
k() { kubectl --context k3d-opennexus-lab -n opennexus-staging "$@"; }
[[ $(cat "$state/phase") == complete && $(stat -c %a "$state") == 700 ]]
before=$(k get jobs,secrets -o json | sha256sum)
if "${start[@]}" "$target" "${approvals[@]}"; then exit 1; else [[ $? == 3 ]]; fi
[[ $(k get jobs,secrets -o json | sha256sum) == "$before" ]]
(cd "$state" && sha256sum --quiet -c SHA256SUMS)
echo 'Wrong target, missing approval, incomplete and completed starts rejected'
# Restore into new databases on the disposable instance only.
for db in identity opennexus; do
    k exec deployment/postgres -- createdb -U postgres "restore_$db"
    k exec -i deployment/postgres -- pg_restore -U postgres -e -d "restore_$db" < "$state/backup/$db.dump"
done
[[ $(k exec deployment/postgres -- psql -U postgres -d restore_identity -XAtqc "SELECT count(*) FROM realm WHERE name='opennexus'") == 1 ]]
[[ $(k exec deployment/postgres -- psql -U postgres -d restore_opennexus -XAtqc 'SELECT count(*) FROM directory.memberships WHERE "IsActive"') == 1 ]]
echo 'Both private database dumps restored and checked'
docker stats --no-stream --format '{{.MemUsage}}' "k3d-$lab-server-0"
bash ci/edge/check.sh
[[ $(k exec deployment/postgres -- psql -U postgres -d identity -XAtqc "SELECT count(*) FROM user_required_action WHERE required_action='UPDATE_PASSWORD'") == 0 ]]
echo 'Initial password rotated'

if [[ ${GITHUB_EVENT_NAME:-} == workflow_dispatch ]]; then
    [[ $GITHUB_ACTOR == "$GITHUB_REPOSITORY_OWNER" && $GITHUB_REF == refs/heads/main ]]
    printf '%s\n' "$DELIVERY_KEY" > "$work/recipient.asc"
    bash staging/delivery.sh seal "$work/received" "$digest" "$work/recipient.asc" "$DELIVERY_PIN" "$RUNNER_TEMP/opennexus-pair.gpg"
fi
