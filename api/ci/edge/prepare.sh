# Synthetic private inputs for the operator invocation.
export WEB_LAB=$(mktemp -d /tmp/web-staging.XXXXXXXX)
(
    cd "$WEB_LAB"
    cp "$KUBECONFIG" kubeconfig
    echo https://crm-demo.lab.test > origin
    echo rehearsal-owner > owner
    openssl req -x509 -newkey rsa:2048 -nodes -days 14 -subj /CN=LabCA -addext basicConstraints=critical,CA:TRUE \
        -keyout ca.key -out tls.crt 2>/dev/null
    for name in edge demo; do
        san=DNS:crm-demo.lab.test
        if [[ $name == demo ]]; then san=DNS:www.lab.test; fi
        openssl req -newkey rsa:2048 -nodes -subj "/CN=$name" -keyout "$name.key" -out req 2>/dev/null
        printf 'subjectAltName=%s\nbasicConstraints=CA:FALSE\nextendedKeyUsage=serverAuth\n' "$san" > ext
        openssl x509 -req -in req -CA tls.crt -CAkey ca.key -CAcreateserial -days 14 -extfile ext -out "$name.crt" 2>/dev/null
    done
    openssl req -x509 -newkey rsa:2048 -nodes -days 14 -subj /CN=webhook.invalid -keyout hook.key -out hook.crt 2>/dev/null
    openssl pkcs12 -export -inkey hook.key -in hook.crt -passout pass: -out webhook.pfx
    cat tls.crt hook.crt > ca-bundle.crt
    chmod 600 kubeconfig edge.key webhook.pfx
)
