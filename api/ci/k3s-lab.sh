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
. ci/edge/prepare.sh
for image in api web; do
    docker exec -i "k3d-$lab-server-0" ctr -n k8s.io images import - < "$work/pair/$image.tar"
done
target=$(kubectl get namespace kube-system -o jsonpath='{.metadata.uid}')
start=(bash staging/first-boot.sh opennexus-staging "$work/pair" "$digest" "$WEB_LAB" --execute)
approvals=(--backup-approved --migrate --setup --create-owner)
if "${start[@]}" 00000000-0000-0000-0000-000000000000 "${approvals[@]}" || "${start[@]}" "$target" --missing --migrate --setup --create-owner; then exit 1; fi
state=$WEB_LAB/state
[[ ! -e $state ]]
# Simulate a crash at the migration boundary. State alone must prevent a restart.
mkdir "$state"
echo starting-migrate > "$state/phase"
if "${start[@]}" "$target" "${approvals[@]}"; then exit 1; else [[ $? == 3 ]]; fi
[[ $(ls -A "$state") == phase ]]
mv "$state" "$work/simulated"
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
