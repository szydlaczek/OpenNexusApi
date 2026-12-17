#!/usr/bin/env bash
# No arguments: inspect only. Never issue certificates or fetch executable content.
set -euo pipefail
umask 077
cd "$(dirname "$0")/../.."
unset HTTP_PROXY HTTPS_PROXY ALL_PROXY http_proxy https_proxy all_proxy
target_uid=
case ${1:-} in
    '') [[ $# == 0 ]] || exit 2 ;;
    --renew|--register-renew) [[ $# == 1 ]] || exit 2 ;;
    --approve-backup-import-migrate-setup-owner-site)
        [[ ( $# == 5 || ( $# == 6 && ${6:-} == --accept-http01-tos-no-email ) ) && $2 =~ ^[0-9a-f-]{36}$ && $3 =~ ^[a-z][a-z0-9-]{2,30}$ &&
           $3 != service-account-bootstrap && ( $4 == /* || $4 == ghcr ) && $5 =~ ^[0-9a-f]{64}$ ]] || exit 2
        target_uid=$2 ;;
    *) exit 2 ;;
esac
rehearsal=false
if [[ ${GITHUB_ACTIONS:-} == true && ${LAB_RUNNER:-} == github-hosted &&
      ${WEB_LAB:-} =~ ^/tmp/web-staging\.[a-zA-Z0-9]+$ ]]; then
    rehearsal=true
    state_disk=$WEB_LAB
    inputs=$WEB_LAB/inputs
    export KUBECONFIG=$WEB_LAB/kubeconfig
    roots=$WEB_LAB/tls.crt
    lineage=$WEB_LAB/source
else
    [[ $EUID == 0 ]] || { echo 'Run locally as root with a trusted environment' >&2; exit 2; }
    state_disk=/var/lib
    inputs=/var/lib/opennexus-staging
    export KUBECONFIG=/etc/rancher/k3s/k3s.yaml
    roots=/etc/ssl/certs/ca-certificates.crt
    lineage=/etc/letsencrypt/live/crm-demo.avero-ui.org
fi
private=$inputs/state
. staging/operator/site.sh
resolve_local() {
    if $rehearsal; then cat "$WEB_LAB/ipv4"; return; fi
    python3 - "$domain" <<'PY'
import ipaddress, socket, sys
records = {r[4][0] for r in socket.getaddrinfo(sys.argv[1], 443, type=socket.SOCK_STREAM)}
if len(records) != 1 or not ipaddress.IPv4Address(next(iter(records))).is_global:
    sys.exit("Expected a single public IPv4 record")
address = records.pop()
with socket.socket() as sock:
    sock.bind((address, 0))
print(address)
PY
}
pair=("$lineage/fullchain.pem" "$lineage/privkey.pem" "$roots")
if [[ ${1:-} == --register-renew ]]; then
    [[ $(cat "$private/phase") == complete ]]
    sha256sum --quiet -c "$private/site.sha256"
    validate_pair "${pair[@]}"
    register_hook
    exit 0
fi
if [[ ${1:-} == --renew ]]; then
    [[ ${RENEWED_LINEAGE:-} == "$lineage" ]] || exit 2
    address=$(resolve_local)
    [[ $(cat "$inputs/ipv4") == "$address" && $(cat "$inputs/origin") == "https://$domain" ]]
    renew_site "${pair[@]}"
    exit 0
fi
[[ ! -e $inputs && ! -L $inputs ]] || { echo 'Prior inputs found. Inspect recovery state.' >&2; exit 3; }
# Independent diagnostics even when capacity is insufficient. Child shells fail
# on their first error. Only a clean result permits creating the input directory.
enroll=false
if [[ ${6:-} == --accept-http01-tos-no-email ]]; then enroll=true; fi
inspect_site() {
    address=$(resolve_local)
    if [[ -e $lineage || -L $lineage ]]; then
        check_site "${pair[@]}"
        if $enroll; then cert_requirements; fi
    else
        check_site "${pair[@]}" --pending-http01
        check_http
        echo 'No certificate yet. HTTP-01 requires explicit agreement.'
        [[ $# == 0 || $enroll == true ]]
    fi
}
failed=0
set +e
( set -e; . staging/operator/capacity.sh )
if (( $? )); then echo 'Capacity or storage check failed' >&2; failed=1; fi
( set -e; . staging/operator/cluster.sh )
if (( $? )); then echo 'Check k3s target, storage class and namespace' >&2; failed=1; fi
( set -e; inspect_site "$@" )
if (( $? )); then echo 'Check local DNS, nginx, existing sites and supplied TLS lineage' >&2; failed=1; fi
set -e
(( failed == 0 )) || exit 1
if [[ $# == 0 ]]; then echo 'Host checks passed. No release selected or changes applied.'; exit 0; fi
release=$4
digest=$5
if [[ $release == ghcr ]]; then
    scratch=$(mktemp -d "$state_disk/.opennexus-fetch.XXXXXXXX")
    trap 'rm -rf "$scratch"' EXIT
    release=$scratch/pair
    bash staging/release.sh fetch "$release" "$digest"
    digest=$(sha256sum "$release/release.txt" | cut -d' ' -f1)
fi
bash staging/release.sh verify "$release" "$digest"
inspect_site "$@"
if $enroll && [[ ! -e $lineage && ! -L $lineage ]]; then issue_certificate; fi
mkdir -m 700 "$inputs"
install -m 600 "$KUBECONFIG" "$inputs/kubeconfig"
install -m 600 "${pair[0]}" "$inputs/edge.crt"
install -m 600 "${pair[1]}" "$inputs/edge.key"
echo "https://$domain" > "$inputs/origin"
echo "$address" > "$inputs/ipv4"
echo "$3" > "$inputs/owner"
# Dedicated at-rest encryption certificate. Keep its private key in the PFX only.
key=$(mktemp "$inputs/key.XXXXXXXX")
(
trap 'rm -f "$key"' EXIT
openssl req -x509 -newkey rsa:3072 -nodes -days 730 -subj /CN=OpenNexus-Webhook-Protection \
    -addext basicConstraints=critical,CA:FALSE -addext keyUsage=keyEncipherment \
    -keyout "$key" -out "$inputs/webhook.crt" 2>/dev/null
openssl pkcs12 -export -inkey "$key" -in "$inputs/webhook.crt" -passout pass: -out "$inputs/webhook.pfx"
)
cat "$roots" "$inputs/webhook.crt" > "$inputs/ca-bundle.crt"
bash staging/first-boot.sh opennexus-staging "$release" "$digest" "$inputs" --execute "$target_uid" \
    --backup-approved --migrate --setup --create-owner --enable-crm-vhost --import-pair
if $enroll; then register_hook; fi
