# Sourced by first-boot. No edits to existing sites, no default listener or HTTP changes.
domain=crm-demo.avero-ui.org
www=www.avero-ui.org
sites=/etc/nginx/conf.d
ng=(nginx)
if $rehearsal; then
    domain=crm-demo.lab.test
    www=www.lab.test
    sites=$inputs/host/conf.d
    ng=(docker exec crm-lab-host nginx -c "$inputs/host/nginx.conf")
fi
site=$sites/opennexus-staging.conf
address=$(cat "$inputs/ipv4")
tls=(curl -q --noproxy '*' -sS --max-time 12 --cacert "$inputs/ca-bundle.crt")
fingerprints() {
    # Default sites may not have an IP SAN. Compare the presented leaf without sending credentials.
    timeout 15 openssl s_client -noservername -connect "$address:443" </dev/null 2>/dev/null |
        openssl x509 -noout -fingerprint -sha256 || return 1
    timeout 15 openssl s_client -connect "$address:443" -servername "$www" </dev/null 2>/dev/null |
        openssl x509 -noout -fingerprint -sha256 || return 1
    "${tls[@]}" --resolve "$www:443:$address" -f -w '%{http_code}' "https://$www/" | sha256sum
}
# Hash only the config dump. docker exec may interleave stderr diagnostics
# with stdout in either order. Keep diagnostics separate and reject warnings.
read_config() (
    log=$(mktemp)
    trap 'rm -f "$log"' EXIT
    "${ng[@]}" -T 2>"$log" || { echo 'Cannot validate nginx configuration' >&2; exit 1; }
    if grep -Fq '[warn]' "$log"; then echo 'Resolve nginx warnings first' >&2; exit 1; fi
)
check_site() {
    [[ $inputs =~ ^/[a-zA-Z0-9._/-]+$ && $(cat "$inputs/origin") == "https://$domain" ]]
    [[ -d $sites && ! -L $sites && ! -e $site && ! -L $site ]]
    python3 - "$domain" "$address" "$rehearsal" <<'PY'
import ipaddress, socket, sys
name, expected, lab = sys.argv[1:]
ip = ipaddress.IPv4Address(expected)
if lab != 'true':
    records = {r[4][0] for r in socket.getaddrinfo(name, 443, type=socket.SOCK_STREAM)}
    if not ip.is_global or records != {str(ip)}:
        sys.exit('DNS must resolve only to the approved public IPv4 address')
with socket.socket() as sock:
    sock.bind(('127.0.0.1',18443))
PY
    openssl x509 -in "$inputs/edge.crt" -checkend 604800 -noout
    openssl x509 -in "$inputs/edge.crt" -pubkey -noout | cmp - <(openssl pkey -in "$inputs/edge.key" -passin pass: -pubout) || {
        echo 'CRM certificate and key do not match' >&2
        exit 1
    }
    openssl verify -purpose sslserver -verify_hostname "$domain" -CAfile "$inputs/ca-bundle.crt" \
        -untrusted "$inputs/edge.crt" "$inputs/edge.crt"
    config=$(read_config)
    [[ $config == *"$sites/*.conf"* && $config == *"$www"* && $config != *"$domain"* &&
       $config != *'conflicting server name'* && $config != *'duplicate default server'* ]]
    grep -Eq "^[[:space:]]*listen[[:space:]]+443[[:space:]][^;]*default_server" <<<"$config"
    original=$(sha256sum <<<"$config")
    unset config
    previous=$(fingerprints)
    echo 'DNS, TLS, existing www and default listener checked'
}
activate_site() (
    upstream=$(k get service api -o jsonpath='{.spec.clusterIP}')
    [[ $upstream =~ ^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$ ]]
    if $rehearsal; then cp "$private/internal.crt" "$inputs/host/public/"; fi
    # Limit the new host to the verified TLS Service. The inner edge owns path and header policy.
    tmp=$(mktemp "$sites/.opennexus.XXXXXXXX")
    rollback() {
        if [[ $site -ef $tmp ]]; then
            rm "$site"
            "${ng[@]}" -t && "${ng[@]}" -s reload
        fi
        rm -f "$tmp"
    }
    trap rollback EXIT
    cat > "$tmp" <<NGINX
server {
    listen 443 ssl;
    server_name $domain;
    ssl_certificate $inputs/edge.crt;
    ssl_certificate_key $inputs/edge.key;
    access_log off;
    error_log /dev/null crit;
    if (\$ssl_server_name != "$domain") { return 421; }
    if (\$host != "$domain") { return 421; }
    location / {
        proxy_set_header Host $domain;
        proxy_ssl_server_name on;
        proxy_ssl_name $domain;
        proxy_ssl_verify on;
        proxy_ssl_trusted_certificate $private/internal.crt;
        proxy_pass https://$upstream:443;
    }
}
NGINX
    now=$(fingerprints)
    [[ $previous == "$now" ]] || { echo "Existing TLS or www response changed" >&2; exit 1; }
    config=$(read_config)
    [[ $(sha256sum <<<"$config") == "$original" ]] || { echo "Existing nginx configuration changed" >&2; exit 1; }
    unset config
    echo "Verified unchanged nginx inputs before activation"
    ln -T "$tmp" "$site"
    result=$("${ng[@]}" -t 2>&1) || { echo "New nginx site configuration rejected" >&2; exit 1; }
    [[ $result != *'[warn]'* ]] || { echo "New nginx site generated warnings" >&2; exit 1; }
    "${ng[@]}" -s reload
    # Reload is asynchronous. Wait for the exact new leaf before requesting discovery.
    expected=$(openssl x509 -in "$inputs/edge.crt" -noout -fingerprint -sha256)
    for attempt in {1..6}; do
        if served=$(timeout 5 openssl s_client -connect "$address:443" -servername "$domain" </dev/null 2>/dev/null |
            openssl x509 -noout -fingerprint -sha256) && [[ $served == "$expected" ]]; then break; fi
        sleep 1
    done
    [[ $served == "$expected" ]] || { echo 'CRM certificate activation failed' >&2; exit 1; }
    "${tls[@]}" --resolve "$domain:443:$address" \
        -f "https://$domain/auth/realms/opennexus/.well-known/openid-configuration" |
        jq -e --arg issuer "https://$domain/auth/realms/opennexus" '.issuer==$issuer' >/dev/null
    now=$(fingerprints)
    [[ $previous == "$now" ]] || { echo "Existing TLS or www response changed" >&2; exit 1; }
    trap - EXIT
    rm "$tmp"
    echo 'CRM SNI active. Existing www response, www leaf and default leaf unchanged'
)
