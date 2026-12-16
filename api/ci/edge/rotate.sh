# Exercise the actual deploy hook. Fail just the first reload in a child process.
(
    export RENEWED_LINEAGE=$WEB_LAB/source
    cp "$WEB_LAB/renewed.crt" "$RENEWED_LINEAGE/fullchain.pem"
    cp "$WEB_LAB/renewed.key" "$RENEWED_LINEAGE/privkey.pem"
    active=$WEB_LAB/host/certs/current/edge.crt
    docker() {
        if [[ ${*: -2} == '-s reload' && ! -e $WEB_LAB/refused ]]; then
            touch "$WEB_LAB/refused"
            return 1
        fi
        command docker "$@"
    }
    export -f docker
    if "${operator[@]}" --renew >"$work/rollback" 2>&1; then exit 1; fi
    grep -F 'Verified prior CRM certificate and sites' "$work/rollback"
    cmp "$active" "$WEB_LAB/edge.crt"
    unset -f docker
    "${operator[@]}" --renew
    cmp "$active" "$WEB_LAB/renewed.crt"
)
