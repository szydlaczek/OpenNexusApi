# Sourced with the explicit first-boot arguments. Only read local and cluster state.
[[ $# == 12 && $1 == opennexus-staging && $4 == /* && $5 == --execute &&
   $6 =~ ^[0-9a-f-]{36}$ && $7 == --backup-approved && $8 == --migrate &&
   $9 == --setup && ${10} == --create-owner && ${11} == --enable-crm-vhost && ${12} == --import-pair ]] || exit 2
inputs=$4
private=$inputs/state
[[ ! -e $private && ! -L $private ]] || { echo 'Prior attempt recorded. Stop for recovery.' >&2; exit 3; }
[[ $(realpath "$inputs") == "$inputs" && $(stat -c %u:%a "$inputs") == "$EUID:700" ]]
for f in kubeconfig edge.key webhook.pfx; do
    [[ -f $inputs/$f && ! -L $inputs/$f && $(stat -c %u:%a "$inputs/$f") == "$EUID:600" ]]
done
export KUBECONFIG="$inputs/kubeconfig"
target_uid=$6
state_disk=$inputs
. staging/operator/cluster.sh
. staging/operator/capacity.sh
bash staging/release.sh verify "$2" "$3"
ctr_cmd=(ctr --address /run/k3s/containerd/containerd.sock --namespace k8s.io)
if $rehearsal; then ctr_cmd=(docker exec -i k3d-opennexus-lab-server-0 ctr -n k8s.io); fi
import_pair() {
    local pair=$1 inventory kind tag id manifest name
    inventory=$("${ctr_cmd[@]}" images list </dev/null)
    # Reject conflicts in either tag before importing anything.
    while read -r kind tag id; do
        [[ $kind == image ]] || continue
        manifest=$(awk -v tag="$tag" '$1==tag {print $3}' <<<"$inventory")
        if [[ -n $manifest ]]; then
            [[ $manifest =~ ^sha256:[0-9a-f]{64}$ ]]
            "${ctr_cmd[@]}" content get "$manifest" </dev/null | jq -e --arg id "$id" '.config.digest==$id' >/dev/null
        fi
    done < "$pair/release.txt"
    while read -r kind tag id; do
        [[ $kind == image ]] || continue
        name=${tag##*/}; name=${name%%:*}
        if ! awk -v tag="$tag" '$1==tag {found=1} END {exit !found}' <<<"$inventory"; then
            "${ctr_cmd[@]}" images import - < "$pair/$name.tar"
        fi
        manifest=$("${ctr_cmd[@]}" images list </dev/null | awk -v tag="$tag" '$1==tag {print $3}')
        [[ $manifest =~ ^sha256:[0-9a-f]{64}$ ]]
        "${ctr_cmd[@]}" content get "$manifest" </dev/null | jq -e --arg id "$id" '.config.digest==$id' >/dev/null
    done < "$pair/release.txt"
    echo 'Verified both imported image IDs'
}
. staging/operator/site.sh
address=$(cat "$inputs/ipv4")
[[ $(cat "$inputs/origin") == "https://$domain" ]]
check_site "$inputs/edge.crt" "$inputs/edge.key" "$inputs/ca-bundle.crt"
