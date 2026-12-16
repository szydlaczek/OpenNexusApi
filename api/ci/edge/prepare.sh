# Sourced inside the disposable runner after the release has been verified.
export WEB_LAB=$(mktemp -d /tmp/web-staging.XXXXXXXX)
web_sha=$(awk '$1=="web"{print $2}' "$work/pair/release.txt")
[[ $web_sha == f3f42a2a23b3fb877eb775dcf9818035a6076de2 ]]
(
    cd "$WEB_LAB"
    git init -q src
    git -C src fetch -q --depth=1 --no-tags https://github.com/szydlaczek/OpenNexusWeb.git "$web_sha"
    git -C src checkout -q "$web_sha" -- dev/realm.py dev/seed.py
    python3 src/dev/realm.py
    openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=LabCA -addext basicConstraints=critical,CA:TRUE \
        -keyout ca.key -out tls.crt 2>/dev/null
    for name in ip demo; do
        san=IP:127.0.0.1
        if [[ $name == demo ]]; then san=DNS:existing.invalid; fi
        openssl req -newkey rsa:2048 -nodes -subj "/CN=$name" -keyout "$name.key" -out req 2>/dev/null
        printf 'subjectAltName=%s\nbasicConstraints=CA:FALSE\nextendedKeyUsage=serverAuth\n' "$san" > ext
        openssl x509 -req -in req -CA tls.crt -CAkey ca.key -CAcreateserial -days 1 -extfile ext -out "$name.crt" 2>/dev/null
    done
)
