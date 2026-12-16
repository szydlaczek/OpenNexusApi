#!/usr/bin/env bash
# Transfers nothing. The recipient compares both SHA-256 pins from the trusted build.
set -euo pipefail
umask 077
tool=$(dirname "$0")/release.sh
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
case ${1:-} in
seal)
    [[ $# == 6 && $5 =~ ^[0-9A-F]{40}$ && $6 == /* && ! -e $6 && ! -L $6 ]] || exit 2
    bash "$tool" verify "$2" "$3"
    export GNUPGHOME=$work
    gpg --batch --import "$4"
    actual=$(gpg --batch --with-colons --list-keys | awk -F: '$1=="pub"{want=1} $1=="fpr" && want {print $10; want=0}')
    [[ $actual == "$5" ]]
    tar -C "$2" -cf - release.txt api.tar web.tar sql/{revision,migrate.sql,SHA256SUMS} |
        gpg --batch --trust-model always --recipient "$5" --encrypt --output "$work/pair.gpg"
    (set -C; cat "$work/pair.gpg" > "$6")
    sha256sum "$6"
    ;;
open)
    [[ $# == 5 && $2 == /* && $3 =~ ^[a-f0-9]{64}$ && $4 =~ ^[a-f0-9]{64}$ && $5 == /* ]] || exit 2
    [[ $(sha256sum < "$2" | cut -d' ' -f1) == "$3" ]]
    mkdir -m 700 "$5"
    # A recipient's public key alone cannot authenticate the builder. Check the
    # ciphertext pin first and admit only ordinary release files, never links.
    gpg --decrypt "$2" | python3 -c '
import pathlib, shutil, sys, tarfile
out = pathlib.Path(sys.argv[1])
(out / "sql").mkdir()
names = set("release.txt api.tar web.tar sql/revision sql/migrate.sql sql/SHA256SUMS".split())
with tarfile.open(mode="r|", fileobj=sys.stdin.buffer) as archive:
    for entry in archive:
        if not entry.isfile() or entry.name not in names:
            raise SystemExit("Unexpected archive entry")
        names.remove(entry.name)
        with (out / entry.name).open("xb") as dest:
            shutil.copyfileobj(archive.extractfile(entry), dest)
if names:
    raise SystemExit("Incomplete archive")
' "$5"
    bash "$tool" verify "$5" "$4"
    ;;
*) exit 2 ;;
esac
