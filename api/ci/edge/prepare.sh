# Synthetic private inputs for the operator invocation.
export WEB_LAB=$(mktemp -d /tmp/web-staging.XXXXXXXX)
(
    cd "$WEB_LAB"
    cp "$KUBECONFIG" kubeconfig
    openssl req -x509 -newkey rsa:2048 -nodes -days 14 -subj /CN=LabCA -addext basicConstraints=critical,CA:TRUE \
        -keyout ca.key -out tls.crt 2>/dev/null
    for name in edge renewed demo; do
        san=DNS:crm-demo.lab.test
        if [[ $name == demo ]]; then san=DNS:www.lab.test; fi
        openssl req -newkey rsa:2048 -nodes -subj "/CN=$name" -keyout "$name.key" -out req 2>/dev/null
        printf 'subjectAltName=%s\nbasicConstraints=CA:FALSE\nextendedKeyUsage=serverAuth\n' "$san" > ext
        openssl x509 -req -in req -CA tls.crt -CAkey ca.key -CAcreateserial -days 14 -extfile ext -out "$name.crt" 2>/dev/null
    done
    mkdir source
    cp edge.crt source/fullchain.pem
    cp edge.key source/privkey.pem
)
