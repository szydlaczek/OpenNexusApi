# Sourced with the explicit first-boot arguments. Only read local and cluster state.
[[ $# == 10 && $1 == opennexus-staging && $4 == /* && $5 == --execute &&
   $6 =~ ^[0-9a-f-]{36}$ && $7 == --backup-approved && $8 == --migrate &&
   $9 == --setup && ${10} == --create-owner ]] || exit 2
inputs=$4
private=$inputs/state
[[ ! -e $private && ! -L $private ]] || { echo 'Prior attempt recorded. Stop for recovery.' >&2; exit 3; }
[[ $(realpath "$inputs") == "$inputs" && $(stat -c %u:%a "$inputs") == "$EUID:700" ]]
for f in kubeconfig edge.key webhook.pfx; do
    [[ -f $inputs/$f && ! -L $inputs/$f && $(stat -c %u:%a "$inputs/$f") == "$EUID:600" ]]
done
export KUBECONFIG="$inputs/kubeconfig"
context=$(kubectl config current-context)
rehearsal=false
server=https://127.0.0.1:6443
if [[ $context == k3d-opennexus-lab && ${LAB_RUNNER:-} == github-hosted && ${GITHUB_ACTIONS:-} == true ]]; then
    rehearsal=true
    server=https://127.0.0.1:6550
else
    [[ $EUID == 0 && $context == default ]]
fi
unset HTTP_PROXY HTTPS_PROXY ALL_PROXY http_proxy https_proxy all_proxy
k() { kubectl --kubeconfig "$KUBECONFIG" --context "$context" -n opennexus-staging "$@"; }
k config view --minify -o json | jq -e --arg server "$server" '
  .clusters[0].cluster as $c | .users[0].user as $u |
  $c.server==$server and ($c["certificate-authority-data"] != null) and
  ($c["insecure-skip-tls-verify"] != true) and ($c["proxy-url"] == null) and
  ($u.exec == null and $u["auth-provider"] == null)' >/dev/null
[[ $(k get namespace kube-system -o jsonpath='{.metadata.uid}') == "$6" ]]
echo "Verified cluster identity"
existing=$(k get namespace opennexus-staging --ignore-not-found -o name)
[[ -z $existing ]]
k get nodes -o json | jq -e '.items | length==1 and .[0].status.nodeInfo.architecture=="amd64" and
  (.[0].status.nodeInfo.kubeletVersion|contains("k3s")) and
  any(.[0].status.conditions[]; .type=="Ready" and .status=="True") and
  all(.[0].status.conditions[]; (.type|endswith("Pressure")|not) or .status=="False")' >/dev/null
k get storageclass local-path -o json | jq -e '.provisioner=="rancher.io/local-path" and .volumeBindingMode=="WaitForFirstConsumer"' >/dev/null
k get pv -o json | jq -e 'all(.items[]; .spec.claimRef.namespace!="opennexus-staging" and
    (.spec.storageClassName!="local-path" or .status.phase!="Available"))' >/dev/null
[[ $(cat "$inputs/origin") == https://127.0.0.1:18443 ]]
openssl x509 -in "$inputs/edge.crt" -checkend 86400 -noout
openssl x509 -in "$inputs/edge.crt" -pubkey -noout | cmp - <(openssl pkey -in "$inputs/edge.key" -passin pass: -pubout)
python3 - <<'PY'
import socket
with socket.socket() as sock:
    sock.bind(('0.0.0.0',18443))
PY
storage=/var/lib/rancher/k3s/storage
if $rehearsal; then storage=$inputs; fi
[[ $(nproc) -ge 2 && $(awk '/MemAvailable:/ {print $2}' /proc/meminfo) -ge 3145728 ]]
[[ $(df -Pk "$storage" | awk 'END {print $4}') -ge 12582912 ]]
[[ $(df -Pk "$inputs" | awk 'END {print $4}') -ge 1048576 ]]
echo "Resource and storage checks passed"
bash staging/release.sh verify "$2" "$3"
ctr_cmd=(ctr --address /run/k3s/containerd/containerd.sock --namespace k8s.io)
if $rehearsal; then ctr_cmd=(docker exec k3d-opennexus-lab-server-0 ctr -n k8s.io); fi
inventory=$("${ctr_cmd[@]}" images list)
while read -r kind tag id; do
    [[ $kind == image ]] || continue
    manifest=$(awk -v tag="$tag" '$1==tag {print $3}' <<<"$inventory")
    [[ $manifest =~ ^sha256:[0-9a-f]{64}$ ]] || { echo "Missing imported tag: $tag"; exit 1; }
    "${ctr_cmd[@]}" content get "$manifest" | jq -e --arg id "$id" '.config.digest==$id' >/dev/null ||
        { echo "Mismatched image config: $tag"; exit 1; }
done < "$2/release.txt"
echo 'Fresh target, capacity, local-path, free port and release IDs checked'
