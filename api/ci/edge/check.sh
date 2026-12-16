#!/usr/bin/env bash
set -euo pipefail
[[ ${GITHUB_ACTIONS:-} == true && ${LAB_RUNNER:-} == github-hosted && $WEB_LAB =~ ^/tmp/web-staging\.[a-zA-Z0-9]+$ ]]
address=$(cat "$WEB_LAB/ipv4")
tls=(curl -q --noproxy '*' -sS --max-time 10 --cacert "$WEB_LAB/tls.crt" --resolve "crm-demo.lab.test:443:$address")
demo() {
    [[ $("${tls[@]}" --resolve "www.lab.test:443:$address" -f https://www.lab.test/) == 'existing site' ]]
}
base=https://crm-demo.lab.test
issuer=$base/auth/realms/opennexus
"${tls[@]}" --retry 5 --retry-delay 1 --retry-all-errors -f "$issuer/.well-known/openid-configuration" \
    -H 'Forwarded: host=other.invalid;proto=http' -H 'X-Forwarded-Host: other.invalid' |
    jq -e --arg issuer "$issuer" '.issuer==$issuer and (.token_endpoint | startswith($issuer + "/"))' >/dev/null
# SNI for the existing site cannot be used with the CRM Host header.
[[ $("${tls[@]}" --resolve "www.lab.test:443:$address" -H 'Host: crm-demo.lab.test' \
      -o /dev/null -w '%{http_code}' https://www.lab.test/) == 421 ]]
for path in auth/admin/ auth/realms/master auth/realms/opennexus/account auth/metrics metrics health/ready; do
    [[ $("${tls[@]}" -o /dev/null -w '%{http_code}' "$base/$path") == 404 ]]
done
# nginx selects the existing default site on an unknown Host, even with CRM SNI.
[[ $("${tls[@]}" -o /dev/null -w '%{http_code}' -H 'Host: other.invalid' "$base/") == 404 ]]
echo 'Named SNI TLS, issuer, forwarded header and private path checks passed'
export HOME="$WEB_LAB/home"
unset XDG_DATA_HOME XDG_CONFIG_HOME
for db in "$HOME/.pki/nssdb" "$HOME/.local/share/pki/nssdb"; do
    mkdir -p "$db"
    certutil -N -d "sql:$db" --empty-password
    certutil -A -d "sql:$db" -n LabCA -t 'C,,' -i "$WEB_LAB/tls.crt"
done
node ci/edge/login.cjs
demo
echo 'Existing 443 site unchanged before and after HTTPS login'
