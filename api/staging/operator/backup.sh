# First-start snapshots only, before handoff. No application traffic permitted.
mkdir "$private/backup"
for db in identity opennexus; do
    k exec deployment/postgres -- pg_dump -U postgres -Fc -d "$db" > "$private/backup/$db.dump"
    test -s "$private/backup/$db.dump"
done
k exec deployment/postgres -- pg_dumpall -U postgres --globals-only > "$private/backup/globals.sql"
k exec deployment/api -c api -- tar -C /keys -cf - . > "$private/backup/keys.tar"
tar tf "$private/backup/keys.tar" | grep 'key-.*xml' >/dev/null
(cd "$private" && sha256sum private.yaml first.sql owner tenant backup/* > SHA256SUMS)
echo initialized > "$private/phase"
sync -f "$private"
echo 'Internal staging initialized. Preserve the entire private state before handoff.'
