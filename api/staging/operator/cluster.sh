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
uid=$(k get namespace kube-system -o jsonpath='{.metadata.uid}')
[[ $uid =~ ^[0-9a-f-]{36}$ ]]
echo "Local cluster UID $uid"
[[ -z $target_uid || $uid == "$target_uid" ]]
echo "Verified cluster identity"
existing=$(k get namespace opennexus-staging --ignore-not-found -o name)
[[ -z $existing ]] || { echo "Namespace already exists" >&2; exit 3; }
k get nodes -o json | jq -e '.items | length==1 and .[0].status.nodeInfo.architecture=="amd64" and
  (.[0].status.nodeInfo.kubeletVersion|contains("k3s")) and
  any(.[0].status.conditions[]; .type=="Ready" and .status=="True") and
  all(.[0].status.conditions[]; (.type|endswith("Pressure")|not) or .status=="False")' >/dev/null
k get storageclass local-path -o json | jq -e '.provisioner=="rancher.io/local-path" and .volumeBindingMode=="WaitForFirstConsumer"' >/dev/null
k get pv -o json | jq -e 'all(.items[]; .spec.claimRef.namespace!="opennexus-staging" and
    (.spec.storageClassName!="local-path" or .status.phase!="Available"))' >/dev/null
