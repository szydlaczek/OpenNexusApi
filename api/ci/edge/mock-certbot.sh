#!/usr/bin/env bash
# Local challenge simulation only. No ACME client or external DNS.
set -euo pipefail
[[ $WEB_LAB =~ ^/tmp/web-staging\.[a-zA-Z0-9]+$ && $GITHUB_ACTIONS == true ]]
domain=crm-demo.lab.test
[[ $* == "certonly --webroot -w $WEB_LAB/host/webroot --cert-name $domain -d $domain --config /dev/null --non-interactive --agree-tos --register-unsafely-without-email --no-directory-hooks" ]]
token=$(openssl rand -hex 24)
file=$4/.well-known/acme-challenge/$token
trap 'rm -f "$file"' EXIT
echo "$token" > "$file"
[[ $(curl -q --noproxy '*' -fsS --max-time 5 --resolve "$domain:80:$(cat "$WEB_LAB/ipv4")" \
    "http://$domain/.well-known/acme-challenge/$token") == "$token" ]]
echo verified >> "$WEB_LAB/mock-probe"
[[ ! -e $WEB_LAB/refuse-issuance ]]
mkdir "$WEB_LAB/source"
cp "$WEB_LAB/edge.crt" "$WEB_LAB/source/fullchain.pem"
cp "$WEB_LAB/edge.key" "$WEB_LAB/source/privkey.pem"
echo 'Synthetic HTTP-01 challenge passed'
