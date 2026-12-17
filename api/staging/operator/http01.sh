# Sourced by start.sh and site preflight. Only the fixed domain can be enrolled.
challenge=$sites/opennexus-http01.conf
webroot=/var/www/opennexus-http01
hooks=/etc/letsencrypt/renewal-hooks/deploy
if $rehearsal; then
    webroot=$WEB_LAB/host/webroot
    hooks=$WEB_LAB/hooks
fi
hook=$hooks/opennexus-staging
http_block() {
    cat <<NGINX
server {
    listen 80;
    server_name $domain;
    access_log off;
    location ~ ^/\\.well-known/acme-challenge/[A-Za-z0-9_-]+\$ {
        root $webroot;
        default_type text/plain;
        try_files \$uri =404;
    }
    location / { return 404; }
}
NGINX
}
hook_body() {
    cat <<HOOK
#!/bin/bash
set -eu
[[ \${RENEWED_LINEAGE:-} == "$lineage" ]] || exit 0
exec /bin/bash "$PWD/staging/operator/start.sh" --renew
HOOK
}
# Never install a privileged callback into a writable checkout.
cert_requirements() {
    [[ $PWD =~ ^/[A-Za-z0-9_./-]+$ && -d $hooks && ! -L $hooks ]]
    if ! $rehearsal; then
        command -v certbot >/dev/null
        systemctl is-enabled --quiet certbot.timer
        systemctl is-active --quiet certbot.timer
        python3 - "$PWD/staging/operator" "$hooks" "$sites" /var/www <<'PY'
from pathlib import Path
import sys
scripts = Path(sys.argv[1])
for path in [*map(Path, sys.argv[1:]), *scripts.glob("*.sh")]:
    for node in (path, *path.parents):
        if node.is_symlink() or node.stat().st_uid or node.stat().st_mode & 0o022:
            sys.exit("Unsafe operator, nginx, hook or webroot path")
PY
    fi
    if [[ -e $hook || -L $hook ]]; then
        [[ -f $hook && ! -L $hook && $(stat -c %u:%a "$hook") == "$EUID:700" ]]
        cmp -s "$hook" <(hook_body)
    fi
}
register_hook() (
    cert_requirements
    if [[ ! -e $hook ]]; then
        tmp=$(mktemp "$hooks/.crm.XXXXXXXX")
        trap 'rm -f "$tmp"' EXIT
        hook_body > "$tmp"
        chmod 700 "$tmp"
        ln -T "$tmp" "$hook"
    fi
    echo 'CRM lineage deploy hook verified'
)
http_baseline() {
    local name
    for name in "$www" "$address"; do
        curl -q --noproxy '*' -sS --max-time 10 --resolve "$name:80:$address" \
            -w '%{http_code} %{redirect_url}' "http://$name/" | sha256sum || return 1
    done
    fingerprints
}
check_http() {
    cert_requirements
    [[ ! -e $challenge && ! -L $challenge && ! -e $webroot && ! -L $webroot ]]
    grep -Eq '^[[:space:]]*listen[[:space:]]+80[[:space:]][^;]*default_server' <<<"$(read_config)"
    if ! $rehearsal; then
        for file in "/etc/letsencrypt/renewal/$domain.conf" "/etc/letsencrypt/archive/$domain"; do
            [[ ! -e $file && ! -L $file ]]
        done
    fi
}
issue_certificate() (
    # Recheck inside the exclusive section. Never replace another attempt.
    exec 9<"$sites"
    flock -n 9
    [[ ! -e $lineage && ! -L $lineage ]]
    check_http
    before=$(http_baseline)
    tmp=$(mktemp "$sites/.crm-http.XXXXXXXX")
    mkdir -m 755 "$webroot"
    token=$(openssl rand -hex 20)
    marker=$webroot/.well-known/acme-challenge/$token
    rollback_http() {
        rm -f "$marker"
        if [[ $challenge -ef $tmp ]]; then
            rm "$challenge"
            "${ng[@]}" -t && "${ng[@]}" -s reload
            [[ $(http_baseline) == "$before" ]] || echo 'Check prior sites after rollback' >&2
        fi
        rm -f "$tmp"
        rmdir "$webroot/.well-known/acme-challenge" "$webroot/.well-known" "$webroot" 2>/dev/null || true
    }
    trap rollback_http EXIT
    install -d -m 755 "$webroot/.well-known" "$webroot/.well-known/acme-challenge"
    echo "$token" > "$marker"
    chmod 644 "$marker"
    http_block > "$tmp"
    config=$(read_config)
    [[ $(sha256sum <<<"$config") == "$original" ]]
    ln -T "$tmp" "$challenge"
    read_config >/dev/null
    "${ng[@]}" -s reload
    probe=(curl -q --noproxy '*' -sS --max-time 5 --resolve "$domain:80:$address")
    for i in {1..6}; do
        if [[ $("${probe[@]}" "http://$domain/.well-known/acme-challenge/$token") == "$token" ]]; then break; fi
        sleep 1
    done
    [[ $("${probe[@]}" -f "http://$domain/.well-known/acme-challenge/$token") == "$token" ]]
    [[ $("${probe[@]}" -o /dev/null -w '%{http_code}' "http://$domain/") == 404 ]]
    [[ $(http_baseline) == "$before" ]]
    rm "$marker"
    if $rehearsal; then client=(bash ci/edge/mock-certbot.sh); else client=(certbot); fi
    "${client[@]}" certonly --webroot -w "$webroot" --cert-name "$domain" -d "$domain" \
        --config /dev/null --non-interactive --agree-tos --register-unsafely-without-email --no-directory-hooks
    validate_pair "${pair[@]}"
    [[ $(http_baseline) == "$before" ]]
    trap - EXIT
    rm "$tmp"
    echo 'CRM HTTP challenge and existing HTTP/TLS sites verified'
)
