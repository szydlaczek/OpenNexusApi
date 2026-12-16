# Use an ephemeral recipient. No private input or test package leaves the runner.
(
    export GNUPGHOME=$work/recipient
    mkdir -m 700 "$GNUPGHOME"
    gpg --batch --passphrase '' --quick-generate-key 'Disposable recipient' rsa3072 encr 1d
    pin=$(gpg --batch --with-colons --list-keys | awk -F: '$1=="fpr" {print $10}')
    gpg --export "$pin" > "$work/public.gpg"
    if bash staging/delivery.sh seal "$work/pair" "$digest" "$work/public.gpg" \
        0000000000000000000000000000000000000000 "$work/wrong.gpg" 2>/dev/null; then exit 1; fi
    [[ ! -e $work/wrong.gpg ]]
    bash staging/delivery.sh seal "$work/pair" "$digest" "$work/public.gpg" "$pin" "$work/pair.gpg"
    cipher=$(sha256sum "$work/pair.gpg" | cut -d' ' -f1)
    if bash staging/delivery.sh open "$work/pair.gpg" "$digest" "$digest" "$work/bad"; then exit 1; fi
    bash staging/delivery.sh open "$work/pair.gpg" "$cipher" "$digest" "$work/received"
    gpgconf --kill gpg-agent
)
echo 'Pinned recipient, encrypted delivery and verified extraction passed'
