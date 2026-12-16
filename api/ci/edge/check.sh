#!/usr/bin/env bash
set -euo pipefail
[[ ${GITHUB_ACTIONS:-} == true && ${LAB_RUNNER:-} == github-hosted && $WEB_LAB =~ ^/tmp/web-staging\.[a-zA-Z0-9]+$ ]]
k=(kubectl --kubeconfig "$KUBECONFIG" --context k3d-opennexus-lab -n opennexus-lab)
"${k[@]}" port-forward --address 127.0.0.1 deployment/api 14443:443 18443:18443 5080:8080 >"$WEB_LAB/forward" 2>&1 &
pid=$!
trap 'kill "$pid" 2>/dev/null || true; wait "$pid" || true' EXIT
for i in {1..50}; do
    [[ $(grep -c '^Forwarding from' "$WEB_LAB/forward") == 3 ]] && break
    sleep .2
done
kill -0 "$pid"
tls=(curl -q --noproxy '*' -sS --max-time 10 --cacert "$WEB_LAB/tls.crt")
demo() {
    [[ $("${tls[@]}" --resolve existing.invalid:14443:127.0.0.1 -f https://existing.invalid:14443/) == 'existing site' ]]
}
demo
"${k[@]}" exec deployment/api -c edge -- sh -ec '
    cp /edge/staging.inc /tmp/staging.inc
    nginx -t -c /edge/nginx.conf
    nginx -s reload -c /edge/nginx.conf'
base=https://127.0.0.1:18443
issuer=$base/auth/realms/web
"${tls[@]}" --retry 5 --retry-delay 1 --retry-all-errors -f "$issuer/.well-known/openid-configuration" \
    -H 'Forwarded: host=other.invalid;proto=http' -H 'X-Forwarded-Host: other.invalid' |
    jq -e --arg issuer "$issuer" '.issuer==$issuer and (.token_endpoint | startswith($issuer + "/"))' >/dev/null
openssl s_client -connect 127.0.0.1:18443 -noservername -verify_ip 127.0.0.1 \
    -verify_return_error -CAfile "$WEB_LAB/tls.crt" </dev/null >/dev/null
for path in auth/admin/ auth/realms/master auth/realms/web/account auth/metrics metrics health/ready; do
    [[ $("${tls[@]}" -o /dev/null -w '%{http_code}' "$base/$path") == 404 ]]
done
[[ $("${tls[@]}" -o /dev/null -w '%{http_code}' -H 'Host: other.invalid' "$base/") == 400 ]]
echo 'No-SNI IP TLS, issuer, forwarded header and private path checks passed'
# Web #44 normally uses a separate token port. Use the exact edge origin instead.
sed 's/, 8443, context=/, 18443, context=/' "$WEB_LAB/src/dev/seed.py" > "$WEB_LAB/seed.py"
python3 "$WEB_LAB/seed.py" "$WEB_LAB" 2>/dev/null || { echo 'Directory seed failed'; exit 1; }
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
