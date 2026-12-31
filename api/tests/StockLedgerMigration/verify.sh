#!/usr/bin/env bash
# Opt-in only. No external database or host configuration.
set -euo pipefail
umask 077
[[ $# == 0 && $EUID != 0 ]] || { echo 'Run without arguments as a non-root user.' >&2; exit 1; }
for tool in dotnet git initdb pg_ctl postgres; do command -v "$tool" >/dev/null; done
[[ $(postgres --version) == *" 17.12"* ]] || { echo 'Use PostgreSQL 17.12.' >&2; exit 1; }

cd "$(dirname "$0")/../.."
[[ ${TMPDIR:-/tmp} == /* ]] || { echo 'Use an absolute TMPDIR.' >&2; exit 1; }
root=$(mktemp -d "${TMPDIR:-/tmp}/ledger.XXXXXXXX")
cleanup() {
    if [[ -f "$root/data/postmaster.pid" ]]; then
        pg_ctl -D "$root/data" -m fast -w stop || return 1
    fi
    rm -rf -- "$root"
}
trap cleanup EXIT
git archive HEAD global.json Directory.Build.props Directory.Packages.props .config/dotnet-tools.json \
    src/Platform/OpenNexus.Platform.{Core,Domain,Persistence} templates/crm-{module,dbcontext,dbcontext-registration,dbcontext-healthcheck} | tar -x -C "$root"
mkdir "$root/Probe"
cp tests/StockLedgerMigration/Program.cs.txt "$root/Probe/Program.cs"
cd "$root"
export HOME="$root" DOTNET_CLI_HOME="$root" DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet tool restore
dotnet new install "$root"/templates/crm-{module,dbcontext,dbcontext-registration,dbcontext-healthcheck}
module=src/Modules/StockLedger
dotnet new crm-module -n StockLedger -o "$module"
dotnet reference add src/Platform/OpenNexus.Platform.Persistence/OpenNexus.Platform.Persistence.csproj \
    --project "$module/OpenNexus.Modules.StockLedger.csproj"
cat > "$module/Domain/StockItem.cs" <<'CS'
namespace OpenNexus.Modules.StockLedger.Domain;
public sealed class StockItem : OpenNexus.Platform.Domain.TenantEntity
{
    private StockItem() { }
    public StockItem(Guid tenant, Guid id) : base(tenant, id) { }
    public long Version { get; private set; } = 17;
}
CS
dotnet new crm-dbcontext --module StockLedger --entity StockItem --table stock_items -o "$module/Persistence"
test -f "$module/Persistence/StockLedgerDbContext.cs"
dotnet new crm-dbcontext-registration --module StockLedger -o "$module/Persistence"
test -f "$module/Persistence/StockLedgerPersistenceExtensions.cs"
dotnet new crm-dbcontext-healthcheck --module StockLedger -o "$module/Persistence"
# Same database and assembly, separate context with no compiled migrations.
for item in crm-dbcontext crm-dbcontext-registration crm-dbcontext-healthcheck; do
    dotnet new "$item" --module EmptyLedger -o "$module/Empty"
done
# Only the scratch module opts in. The first discovery pass leaves the helper unused.
cat > "$module/StockLedgerModule.cs" <<'CS'
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenNexus.Modules.EmptyLedger.Persistence;
using OpenNexus.Modules.StockLedger.Persistence;
using OpenNexus.Platform.Core.Modules;

namespace OpenNexus.Modules.StockLedger;
public sealed class StockLedgerModule : IModule
{
    public string Id => "stockledger";
    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        if (configuration["Probe:OptIn"] == "yes")
        {
            services.AddStockLedgerPersistence(configuration);
            services.AddEmptyLedgerPersistence(configuration);
            services.AddHealthChecks()
                .AddCheck<StockLedgerDatabaseHealthCheck>("stockledger-postgres", tags: ["ready"])
                .AddCheck<EmptyLedgerDatabaseHealthCheck>("emptyledger-postgres", tags: ["ready"]);
        }
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) { }
}
CS
cat > Probe/Probe.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../src/Modules/StockLedger/OpenNexus.Modules.StockLedger.csproj" />
    <PackageReference Include="Microsoft.EntityFrameworkCore.Design" PrivateAssets="all" />
  </ItemGroup>
</Project>
XML
ef=(--project "$module" --startup-project Probe --context StockLedgerDbContext --configuration Release --no-build)
dotnet build Probe -c Release
dotnet ef migrations add InitialStockLedger -o Persistence/Migrations "${ef[@]}"
dotnet build Probe -c Release --no-restore
dotnet ef migrations script --idempotent -o "$root/ledger.sql" "${ef[@]}"
dotnet ef migrations has-pending-model-changes "${ef[@]}"

# A private socket inside the new data directory. Never bind a TCP port.
initdb -D data -U postgres --no-locale -E UTF8 --auth-local=trust --auth-host=reject >/dev/null
printf "listen_addresses = ''\nport = 5432\nunix_socket_directories = '.'\n" >> data/postgresql.conf
pg_ctl -D "$root/data" -l "$root/server.log" -w start
dotnet Probe/bin/Release/net10.0/Probe.dll
pg_ctl -D "$root/data" -m fast -w stop
dotnet Probe/bin/Release/net10.0/Probe.dll stopped
pg_ctl -D "$root/data" -l "$root/server.log" -w start
dotnet Probe/bin/Release/net10.0/Probe.dll restarted

# Change only the scratch EF model after verifying the initial build and its data.
sed -i '/entity.HasKey(row => row.Id);/a\        entity.Property<int>("SortHint").HasDefaultValue(7);' "$module/Persistence/StockLedgerDbContext.cs"
dotnet build Probe -c Release --no-restore
dotnet ef migrations add AddSortHint -o Persistence/Migrations "${ef[@]}"
dotnet build Probe -c Release --no-restore
dotnet ef migrations has-pending-model-changes "${ef[@]}"
dotnet ef migrations script InitialStockLedger AddSortHint --idempotent -o upgrade.sql "${ef[@]}"
dotnet ef migrations script AddSortHint InitialStockLedger -o downgrade.sql "${ef[@]}"
dotnet Probe/bin/Release/net10.0/Probe.dll upgrade
