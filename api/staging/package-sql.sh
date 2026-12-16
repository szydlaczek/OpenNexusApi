#!/usr/bin/env bash
# Run from a clean release checkout after restore. This command never connects to the target.
set -euo pipefail
cd "$(dirname "$0")/.."
out=${1:?Provide a new absolute directory outside the checkout}
changes=$(git status --porcelain --untracked-files=normal -- ..)
[[ -z $changes ]] || { echo "Use a clean checkout" >&2; exit 1; }
[[ $out == /* && ! -e $out ]] || exit 1
umask 077
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
export ASPNETCORE_ENVIRONMENT=Development DOTNET_ENVIRONMENT=Development LocalInfrastructure__Enabled=false
export ConnectionStrings__Postgres='Host=127.0.0.1;Port=1;Database=offline;Username=offline'
export ConnectionStrings__RabbitMq='amqp://127.0.0.1:1/'
dotnet build src/Host/OpenNexusApi -c Release --no-restore
sql="$work/migrate.sql"
for context in Operations Directory Customers Metadata Contacts Activities Sales Integrations; do
    project="src/Modules/$context"
    if [[ $context == Operations ]]; then project=src/Platform/OpenNexus.Platform.Persistence; fi
    dotnet ef migrations script --idempotent --no-build --configuration Release --project "$project" \
        --startup-project src/Host/OpenNexusApi --context "${context}DbContext" --output "$work/$context.sql"
    test -s "$work/$context.sql"
    printf '\n-- %sDbContext\n' "$context" >> "$sql"
    # Strip the UTF-8 BOM before concatenating the scripts for psql.
    LC_ALL=C sed '1s/^\xEF\xBB\xBF//' "$work/$context.sql" >> "$sql"
done
git rev-parse HEAD > "$work/revision"
(cd "$work" && sha256sum revision migrate.sql > SHA256SUMS)
mkdir "$out"
cp "$work"/{migrate.sql,revision,SHA256SUMS} "$out/"
