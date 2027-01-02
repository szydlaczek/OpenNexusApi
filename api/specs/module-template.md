# GEN-01 — Local module and feature templates

**Partial.** The repository-local [crm-module template](../templates/crm-module/.template.config/template.json) creates the smallest buildable module for an isolated copy of the API source layout. Its identity is `OpenNexus.Templates.Module.v1`. It inherits [shared build settings](../Directory.Build.props) and needs the repository SDK. No package is published.

## crm-module contract

- Supply a fresh ASCII name of 1–48 characters beginning with an uppercase letter and continuing with letters or digits. Use a dedicated output directory. Check for case-insensitive directory and module ID collisions first. The template excludes the seven current module names and reserved device names. It cannot discover future collisions. Keep those exclusions current as modules are added.
- A rejected name produces no files. SDK 10.0.115 can still report success and create an empty output directory. Check the generated project before building. Never use `--force` to merge into existing output.
- The implementation references Platform.Core and its own Domain, excludes `Domain/**/*.cs` and provides a public parameterless [IModule](../src/Platform/OpenNexus.Platform.Core/Modules/IModule.cs) with a lowercase ID and empty registration methods. Domain starts empty and references only Platform.Domain. No example aggregate or data access is implied.
- There are no post-actions, host or solution edits, routes, permissions, feature handlers, persistence, migrations or generated tests. [Discovery](../src/Platform/OpenNexus.Platform.Core/Modules/ModuleExtensions.cs) requires a separate reviewed integration step. Keep the generated assembly outside host output.

## Tenant entity starter

In the isolated CLI home from `api`, run `dotnet new install "$PWD/templates/crm-tenant-entity"`. From the scratch module root with an existing Domain project, run

```bash
dotnet new crm-tenant-entity --module StockLedger --entity StockItem -o Domain
```

Both options are required. Expect only `Domain/StockItem.cs`. Use the [context](#single-tenant-entity-mapping) naming restrictions. Entity names also exclude the generated and inherited member names, kernel type names and `Guid`, case-insensitively. Invalid names emit no files even when the CLI reports success. Check existing types and paths manually. Never force an overwrite.

The sealed [TenantEntity](../src/Platform/OpenNexus.Platform.Domain/Entity.cs) implements `IAggregateRoot`. Only `Create(Guid tenantId)` constructs it publicly. Expect a new nonempty ID, the supplied tenant and a privately set long version starting at 1. The kernel rejects an empty tenant. Both constructors are private, including the parameterless one for materialization. Use a trusted tenant scope. Design business fields, invariants, version advancement, mapping, authorization and registration separately. Generation adds no project references or post-actions.

## Tenant DbContext starter

Install [crm-dbcontext](../templates/crm-dbcontext/.template.config/template.json) separately. Use the exact module name in a fresh `Persistence` directory. In addition to the module naming rules, this starter rejects `audit`, `messaging`, `wolverine` and `public` regardless of case. Check the lowercase schema against the target inventory before integration. The template cannot detect other collisions.

Only `StockItems2DbContext.cs` is emitted for `--module StockItems2`. The implementation project needs an explicit [Platform.Persistence](../src/Platform/OpenNexus.Platform.Persistence/OpenNexus.Platform.Persistence.csproj) reference. The [manual example](#manual-generation) adds it only in scratch. The default context maps no module tables. Neither variant adds a project reference, domain type, migration, registration or provider settings.

Like [Customers](../src/Modules/Customers/Persistence/CustomersDbContext.cs), the context forwards typed options, tenant and audit actor to [TenantDbContext](../src/Platform/OpenNexus.Platform.Persistence/TenantDbContext.cs), calls the base model configuration and sets the default schema to `stockitems2`. The base guards tracked tenant writes and prepares audit and Outbox records during `SaveChanges`. It does **not** add tenant read filters or authorize operations. Raw SQL and bulk writes bypass these tracked-write safeguards.

Before adding data, review each tenant mapping against [Contacts](../src/Modules/Contacts/Persistence/ContactsDbContext.cs). Require `TenantId == CurrentTenantId` filtering, nonempty tenant checks, tenant-qualified alternate and foreign keys, and concurrency checks on tenant and version. Enforce current operation and record access in a trusted scope. Test cross-tenant reads and writes including detached updates.

The default schema alone does not select migration history. In a future reviewed integration follow [ContactsModule](../src/Modules/Contacts/ContactsModule.cs) and use `options.UseNpgsql(connectionString, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "stockitems2"))` with the same schema at design time and runtime. Apply [Operations](../src/Platform/OpenNexus.Platform.Persistence/Operations/OperationsDbContext.cs) first. It owns the shared audit and messaging tables.

### Single tenant entity mapping

For a fresh context, supply both `--entity` and `--table` to map one existing public [TenantEntity](../src/Platform/OpenNexus.Platform.Domain/Entity.cs) with a mapped `Version` property in `OpenNexus.Modules.<Module>.Domain`. Use the same installation and Persistence reference as above. For example, from an isolated project containing `StockItem`, run

```bash
dotnet new crm-dbcontext --module StockLedger --entity StockItem --table stock_items -o Persistence
```

Expect only `Persistence/StockLedgerDbContext.cs`. Omitting both options keeps the empty context. A partial pair or invalid name emits no files. Never force an overwrite. Entity names follow the module identifier format with reserved device, existing module and infrastructure type names excluded. Use a lowercase ASCII letter followed by lowercase letters, digits or underscores for the table, at most 40 characters to leave room for the constraint name. Shared table names, `efmigrationshistory`, device names and the `pg_` prefix are reserved. Check project and database collisions manually. The CLI cannot inspect type inheritance or schema ownership.

The mapping uses `Set<StockItem>()`, table `stockledger.stock_items`, primary key `Id`, alternate key `(TenantId, Id)`, a nonempty tenant constraint and concurrency tokens on `TenantId` and `Version`. The filter reads `CurrentTenantId` from each context instance. Configure version initialization and advancement in the domain. Review fields, relationships, tenant-qualified foreign keys, indexes, operation and record permissions, registration and migrations separately. A tenant predicate alone cannot authorize a caller.

### Explicit DbContext registration

Install [crm-dbcontext-registration](../templates/crm-dbcontext-registration/.template.config/template.json) separately with `dotnet new install "$PWD/templates/crm-dbcontext-registration"` from `api` in the isolated CLI home. From the scratch module directory containing `Persistence/StockLedgerDbContext.cs` run

```bash
dotnet new crm-dbcontext-registration --module StockLedger -o Persistence
```

Use the exact existing module name and the same naming and schema exclusions as `crm-dbcontext`. Check that `StockLedgerPersistenceExtensions.cs` is the only new file. The template cannot verify the context exists. Never force an overwrite. It leaves `IModule`, project references and discovery unchanged.

After separate review, import `OpenNexus.Modules.StockLedger.Persistence` and call `services.AddStockLedgerPersistence(configuration)` once inside that module's `RegisterServices`. As in [Contacts](../src/Modules/Contacts/ContactsModule.cs), the helper registers the scoped context and options with Npgsql and history `stockledger.__EFMigrationsHistory`. Missing or blank `ConnectionStrings:Postgres` fails before registration with a fixed message. The helper supplies no connection defaults, tenant or audit services. The host must provide the trusted scope and audit actor. Registration does not open a connection, apply migrations or add permissions, routes or health checks.

The offline probe calls [AddModules](../src/Platform/OpenNexus.Platform.Core/Modules/ModuleExtensions.cs) with a scratch-only `IModule` that explicitly uses the helper. The generated module stays empty. The probe checks configuration failures, scoped lifetimes, the configured provider with a closed connection, history SQL and distinct tenant parameters across two scopes sharing one EF model. This checks registration only. Database access and real host integration remain separate.

## Database health check starter

From `api` in the isolated CLI home install [crm-dbcontext-healthcheck](../templates/crm-dbcontext-healthcheck/.template.config/template.json) with `dotnet new install "$PWD/templates/crm-dbcontext-healthcheck"`. From the scratch module with an existing context run

```sh
dotnet new crm-dbcontext-healthcheck --module StockLedger -o Persistence
```

The same module restrictions as `crm-dbcontext` apply. Expect only `Persistence/StockLedgerDatabaseHealthCheck.cs`. Never force an overwrite. Generation makes no registrations. After separate review, inside the module's `RegisterServices` alongside the scoped context registration, use

```csharp
services.AddHealthChecks().AddCheck<StockLedgerDatabaseHealthCheck>("stockledger-postgres", tags: ["ready"]);
```

The check requires compiled migrations, connectivity and no pending migrations. Missing migrations, unavailable storage and failed checks return fixed unhealthy results without exception details. Cancellation propagates. The check needs no bound tenant or user, reads no business rows and never applies migrations. Success cannot rule out schema drift or establish identity provider availability, grants or whole-application readiness.

## Entity metadata starter

The optional [crm-metadata template](../templates/crm-metadata/.template.config/template.json) emits one static factory in the module namespace. Pass the exact module name and a singular entity name using the naming rules above. The lowercase identifier joins the two names with a dot. Check for collisions before integration. The initial label is the entity name.

Like [Contacts](../src/Modules/Contacts/ContactsMetadata.cs), the factory returns [EntityMetadata](../src/Platform/OpenNexus.Platform.Core/Metadata/EntityMetadata.cs). It requires the caller to supply an existing read permission definition. It declares no fields or operations and registers nothing. Only Platform.Core is required. The registry checks that the permission name exists in its catalog. It cannot decide whether that permission is appropriate for the entity. Review the identifier, label, read policy, actual fields and supported operations before considering registration.

## Read-only feature starter

Install [crm-read](../templates/crm-read/.template.config/template.json) separately and run it in a fresh feature directory inside the isolated module. Pass the exact module name via `--module` and an operation stem via `-n`, for example `GetStockSummary`. Both inputs follow the module name rules above. Verify the directory and namespace match manually. The template cannot inspect the enclosing project.

For this step, the scratch implementation project needs an explicit [Platform.Application](../src/Platform/OpenNexus.Platform.Application/Requests.cs) reference. The generator writes one file with a parameterless typed query, empty response and Wolverine handler. In the file name and source, `__FEATURE__` becomes the operation stem. In the namespace, `__MODULE__` becomes the module name. For example, `GetStockSummaryQuery` derives from `MembershipRequest<GetStockSummaryResponse>` and declares active tenant membership. Membership alone can include machine principals. The handler always throws `RequestAccessDeniedException`, including on direct invocation. Before allowing any read, specify actor eligibility, permission and record visibility, implement tenant scoping and test through a scoped bus. No endpoint, registration, grant, storage or post-action is generated.

### Guarded read

Pass `--guarded` explicitly to `crm-read` to declare a human-only permission. The key joins the lowercase module name and operation stem with a dot. For example, `StockItems2` and `GetStockDetails` produce `stockitems2.getstockdetails`. Check normalized names for collisions and review their long-term stability before any integration. The CLI accepts no permission string or machine opt-in. Without the flag the existing membership-only starter is unchanged.

The query owns a [PermissionDefinition](../src/Platform/OpenNexus.Platform.Core/Security/PermissionCatalog.cs) with API keys disabled. Its access declaration requires active membership and the exact grant, even if a caller changes the inherited permission property. No permission is registered or assigned. The handler still denies every call. Review any future catalog registration separately, including its effect on Owners and role assignments.

## Read denial test starter

[crm-read-test](../templates/crm-read-test/.template.config/template.json) emits one xUnit Fact for an existing `crm-read` starter. Supply the module name, the query stem used with `-n` (without `Query`) and the exact kind, `membership` or `guarded`. Use a fresh directory in an existing isolated xUnit project that references the sample module. The template cannot inspect the project. Compilation resolves the query, response and handler. Use the same name rules as the query starter. Check the output file even if the SDK reports success. The test checks the selected request base and expects the handler to throw `RequestAccessDeniedException` on direct invocation.

```bash
# From api/, with a temporary CLI home and an existing scratch test project
dotnet new install "$PWD/templates/crm-read-test"
cd "$scratch"
dotnet new crm-read-test --module StockItems2 --query GetStockSummary --kind membership -o tests/Unit/StockItems2/GetStockSummary
test -f tests/Unit/StockItems2/GetStockSummary/GetStockSummaryQueryTests.cs
dotnet test tests/Sample.Tests.csproj -c Release --filter FullyQualifiedName~GetStockSummaryQueryTests
```

For a query created with `crm-read --guarded`, pass `--kind guarded`. The template adds no project, references or packages and runs no commands. A normal return must fail the assertion. Replace this starter with operation-specific tests before enabling reads. Direct invocation does not verify middleware, membership or grants.

## Command starter

[crm-command](../templates/crm-command/.template.config/template.json) uses the same module and operation naming rules as `crm-read`. Choose a distinct operation stem in a fresh feature directory. Its single file defines an empty input DTO, a typed command implementing `IHasInput<TInput>`, an empty outcome and a handler that always denies execution. The input contract supports the platform [input validation adapter](../src/Platform/OpenNexus.Platform.Application/RequestValidation.cs). The template registers no validators, routes or grants and performs no writes.

Membership is insufficient to authorize a write. Before replacing the denial, define actor eligibility and an operation-specific permission, enforce current tenant and record access, register input validation, and specify domain invariants, concurrency, transaction boundaries and audit requirements. Verify denial before validation, cross-tenant isolation, revocation, rollback and the authorized result through the scoped bus before connecting any caller.

### Guarded command

Opt in with `crm-command --guarded`. Like guarded reads, this declares a human-only key from the lowercase module and operation names. Use distinct stems across reads and commands because the key omits the operation kind. The command keeps `IHasInput<TInput>` and derives from `HumanPermissionRequest<TOutcome>`. Its `Access` always uses `RequiredPermission.Name`, including on a copy with a substituted inherited `Permission`. Nothing registers or grants the permission. The handler still denies direct calls with valid input.

Without the flag the command and test retain their membership-only defaults. The generated `AdjustStock` command and test matched their pre-change files byte for byte on SDK 10.0.115.

## Command denial test starter

Install [crm-command-test](../templates/crm-command-test/.template.config/template.json) locally from `api` with `dotnet new install "$PWD/templates/crm-command-test"` using the temporary CLI home. In the isolated xUnit project referencing the generated module, choose a fresh directory and supply the exact module and existing command stem without the `Command` suffix. Both follow the naming and collision checks above.

```bash
dotnet new crm-command-test --module StockItems2 --command AdjustStock -o Unit/StockItems2/AdjustStock
```

Expect only `AdjustStockCommandTests.cs`. The template runs no post-actions and cannot inspect the project. The Fact constructs the empty `AdjustStockInput`, checks the command's membership request type and expects `RequestAccessDeniedException` from direct handler invocation. It does not exercise middleware, validation or business rules. Replace it with operation-specific coverage before enabling writes.

For a guarded command, pass `--guarded` to the test starter too. After installing both templates in the temporary CLI home, run from the scratch root with an existing module and referencing test project.

```bash
dotnet new crm-command --guarded --module StockItems2 -n RecordStock -o src/Modules/StockItems2/Features/RecordStock
dotnet new crm-command-test --guarded --module StockItems2 --command RecordStock -o tests/Unit/StockItems2/RecordStock
```

The generated Fact checks the human permission request type and the same direct denial.

## Isolated verification

From `api`, run the architecture suite with `dotnet test tests/OpenNexusApi.Tests -c Release --filter FullyQualifiedName~Architecture`. The [template test](../tests/OpenNexusApi.Tests/Architecture/ModuleTemplateTests.cs) uses a temporary CLI home and source tree, rejects invalid names by checking output, verifies project boundaries, builds the sample and checks the compiled module type and ID. It generates both read variants, both command variants and both metadata factories in the same module and checks the source tree for unintended writes after each step. It checks the compiled handler signatures and verifies direct denial for the default query and command. The second build runs the [isolated Wolverine probe](../tests/OpenNexusApi.Tests/Architecture/ReadProbe/Program.cs.txt) through a project reference to the generated module. The test also copies the repository xUnit project settings into scratch, keeping only the test SDK, xUnit, its adapter and the generated module reference. It checks one file per invocation and all four named passing results in the TRX report.

The same probe inspects the empty context through Npgsql offline. It checks the EF design-time default schema and exactly three relational tables (`audit.entries`, `messaging.outbox` and `messaging.receipts`), all excluded from module migrations. It checks the provider's history creation SQL using the sample module ID. The harness generates `StockLedger.Domain.StockItem` inside the existing StockItems2 Domain project to reuse the sample build. It checks compiled assembly references, private constructors, the private version setter, rejection of an empty tenant and distinct IDs at version 1 in two tenant scopes. The existing mapped context checks cover keys, check constraint, concurrency flags, history and shared table exclusions. Two successive contexts reuse one EF model. The probe checks both the `TenantId` predicate and each distinct parameter value in `ToQueryString()`. These checks run without a connection.

A separate one-off PostgreSQL 17.12 check used a disposable database, Operations migrations and the generated context's creation SQL. Two synthetic tenants each read only their own row. Detached updates using a foreign ID with the caller's tenant or a stale version raised `DbUpdateConcurrencyException`. A matching update succeeded. Final versions were 3 and 2 with three audit and three Outbox rows for the two inserts and one update. This exercise covered the sample mapping only. It did not test runtime authorization or a module migration.

The harness checks missing command test arguments, invalid names and refusal to overwrite the existing file. For each negative control it changes one generated handler in scratch to return its typed result, reruns the sample test project without restoring packages and restores the source. Separate TRX reports must show only the corresponding Fact failing for `GetStockDetails` and `AdjustStock` respectively because no `RequestAccessDeniedException` was thrown. A build error or missing test cannot satisfy this check. The harness removes its temporary tree afterwards.

The probe pairs the generated `StockItemMetadata` and `StockBinMetadata` factories with the guarded reads `GetStockDetails` and `ListStockBins`, respectively. One temporary registry must resolve `stockitems2.stockitem` and `stockitems2.stockbin` with the expected module, labels and distinct read keys, without fields or operations. A catalog containing only one key must accept its descriptor alone and reject the pair in either missing-key case. The generated module must add no services or routes.

### StockLedger migration rehearsal

From `api` on Linux, run `bash tests/StockLedgerMigration/verify.sh` as a non-root user. Use Bash, Git, tar, GNU sed, the pinned SDK, NuGet restore access and PostgreSQL 17.12 server tools (`initdb`, `pg_ctl`, `postgres`) on PATH. Use a short absolute `TMPDIR` with room for builds and the cluster. The [script](../tests/StockLedgerMigration/verify.sh) takes no arguments. It starts a fresh server with only a private Unix socket and stops it before removing scratch on exit. This optional check is separate from the offline architecture suite.

The script copies templates, build settings, the tool manifest and Platform projects from Git HEAD. It generates `StockLedger`, its mapped context and the registration helper alongside its own synthetic version-17 `StockItem`. This separate rehearsal does not use the tenant entity starter. Only the temporary module uses `Probe:OptIn`. The [probe](../tests/StockLedgerMigration/Program.cs.txt) first checks that `AddModules` discovers the module without registering its context when the helper is disabled. With opt-in, `RegisterServices` calls `AddStockLedgerPersistence` using only the private socket configured in memory. Runtime resolves the context from DI. `LedgerFactory` is exclusively for offline EF tooling. Both paths use `stockledger.__EFMigrationsHistory`. The API host is absent.

Release builds bracket `dotnet ef migrations add InitialStockLedger`. The script checks for pending model changes, applies the real Operations migrations with history in `messaging` and executes the module's idempotent SQL twice. After the first execution, two scoped tenants insert distinct items. The probe seeds one synthetic receipt per Outbox event without running a subscriber. After both writes and again after replay, each tenant reads exactly its own version-17 item through a fresh scope using the generated query filter.

Both passes check the six expected tables, exact migration IDs and two audit entries paired to Outbox events by event ID. Tenant identity comes from the corresponding audit row. Ordered snapshots must preserve both full items, both histories and both audit/Outbox pairs with receipts across replay.

The scratch module registers two checks only with opt-in. The scoped health service runs without a bound tenant or audit actor. The empty context always reports missing compiled migrations. StockLedger reports pending migrations before its SQL, healthy after each pass, unavailable when the private server stops and healthy again after restart. Stop and restart use fresh probe processes. The probe checks fixed descriptions, empty result data, absent exceptions and direct propagation of a pre-cancelled token.

After restart the script adds a shadow integer property to the scratch mapping and scaffolds `AddSortHint` with EF. It checks model consistency and generates SQL in both directions. The probe checks the expected column change and local history reference and rejects SQL mentioning audit or messaging. The second build reports pending migrations against the populated initial schema.

The probe applies the idempotent upgrade twice, runs the EF downgrade to `InitialStockLedger` once and reapplies the upgrade. Each step compares the original columns, first migration row, Operations history, audit, Outbox and receipts with the initial snapshot. It checks exact applied IDs, column presence and fresh scoped reads for both tenants. Both rows receive the default `7`. Downgrade drops `SortHint` and makes the second build unhealthy until re-upgrade. Only the original projection is read while downgraded. Dropping the column destroys any values stored there. Re-upgrade recreates the default.

Verified on disposable PostgreSQL 17.12 with SDK 10.0.115 and EF CLI 10.0.15. This covers only this synthetic schema transition. Existing deployments, general rollback safety, message delivery and business authorization remain untested.

### GEN-02 guarded query consistency

One sample build includes two `crm-read --guarded` operations, `GetStockDetails` and `ListStockBins`. The architecture test checks each file path, namespace, query and response type, and the exact `Handle(query, CancellationToken)` signature returning `ValueTask<TResponse>`. Both permission definitions and access declarations must match their respective keys, `stockitems2.getstockdetails` and `stockitems2.liststockbins`. One temporary catalog must accept both distinct keys with no API-key eligibility. Both queries run through the scoped bus in the same generated module.

### GEN-02 cross-module consistency

The same isolated probe references generated StockItems2 and StockArchive projects. Both contain a guarded `GetStockDetails` and a `StockItem` descriptor. `AddModules` must discover each exactly once alongside the scratch StockLedger registration fixture. Neither generated module may register services, grants or endpoints. A shared catalog and registry must keep both human-only permissions and both entity types distinct under `stockitems2` and `stockarchive`. Substituting the first permission name into the second definition must trigger the catalog's duplicate-name error. All five Release architecture tests passed. The combined registry resolved `stockitems2.stockitem` and `stockarchive.stockitem` with their respective `stockitems2.getstockdetails` and `stockarchive.getstockdetails` permissions. This covers compiled declarations and discovery. Wolverine dispatch remains limited to StockItems2.

### GEN-02 scoped dispatch

The test copies the probe into the temporary tree. Its console host pins Wolverine discovery to StockItems2 and uses the platform [request policy](../src/Platform/OpenNexus.Platform.Application/ApplicationRequestPolicy.cs). Each scoped bus invokes a generated query or command with its exact response type. Synthetic principals, tenant contexts and membership responses isolate the test from JWT validation and Directory. No broker, database or HTTP listener is needed. The module must map zero endpoints.

For the default query and command with valid input, the expected outcomes are below.

| Caller | Membership lookups | Expected denial |
| --- | --- | --- |
| Anonymous | 0 | Authentication required before the handler |
| Authenticated without a tenant | 0 | Access denied before the handler |
| Inactive member | 1 | Access denied before the handler |
| Active member without grants | 1 | Access denied inside the generated handler |

For one active human in one tenant, dispatch both guarded queries with only the bins grant, then both with only the details grant. Keep the details claim on the principal throughout. Each invocation must perform one current access lookup. The matching handler must deny the request and the middleware must stop the other query before its handler runs.

For the additional `GetStockDetails` cases, a temporary catalog must contain the expected key and no machine permissions. Inactive membership with a stale grant, a token claim alone, a substituted permission and a revoked grant must all stop before the handler. Only an active human with the exact current grant reaches handler denial. A machine principal must stop before the membership lookup even when the test provider would return the grant.

A returned response always fails the test. The probe distinguishes identical access exceptions by checking for the compiled handler type in the exception stack. For commands the probe alone registers an empty input validator and `AddInputValidation`. For the default command with a null input, inactive membership must cause access denial before validation. Active membership must cause a validation error before handler execution. With a present input, the table above applies.

For `RecordStock` the probe checks the compiled handler signature and a temporary catalog containing `stockitems2.recordstock` with API keys disabled. With null input, inactive membership, a claim alone, a substituted read grant and revocation on the same principal must each yield access denial before validation. A machine stops before membership lookup. An active human with the exact current grant gets a validation error for null input and reaches handler denial with a present input. After revocation even a present input stops before the handler. The probe uses synthetic access responses and registers validators only in its temporary host.

Before implementing a business read, document the eligible actor types, required operation permission and record visibility. Verify current membership and permission before any data read. Apply tenant and record restrictions in the source query before projection or counting. Test the allowed result, cross-tenant denial and revocation with the same identity through the scoped bus and authoritative access provider.

### Manual generation

To inspect a sample manually, run these Bash commands from `api` after checkout. The scratch directory contains the CLI installation and output. Discard it when finished.

```bash
(
  set -eu
  scratch=$(mktemp -d)
  echo "$scratch"
  export HOME="$scratch" DOTNET_CLI_HOME="$scratch" NUGET_PACKAGES="$scratch/packages"
  git archive HEAD global.json Directory.Build.props Directory.Packages.props \
    src/Platform/OpenNexus.Platform.Core src/Platform/OpenNexus.Platform.Domain \
    src/Platform/OpenNexus.Platform.Application src/Platform/OpenNexus.Platform.Persistence | tar -x -C "$scratch"
  dotnet new install "$PWD/templates/crm-module" "$PWD/templates/crm-metadata"
  dotnet new install "$PWD/templates/crm-read" "$PWD/templates/crm-command"
  dotnet new install "$PWD/templates/crm-dbcontext"
  cd "$scratch"
  out=src/Modules/StockItems2
  test ! -e "$out"
  dotnet new crm-module -n StockItems2 -o "$out"
  test -f "$out/OpenNexus.Modules.StockItems2.csproj"
  metadata="$out/Metadata/StockItem"
  test ! -e "$metadata"
  dotnet new crm-metadata --module StockItems2 -n StockItem -o "$metadata"
  test -f "$metadata/StockItemMetadata.cs"
  project="$out/OpenNexus.Modules.StockItems2.csproj"
  dotnet build "$project" -c Release

  dotnet reference add src/Platform/OpenNexus.Platform.Application/OpenNexus.Platform.Application.csproj --project "$project"
  dotnet reference add src/Platform/OpenNexus.Platform.Persistence/OpenNexus.Platform.Persistence.csproj --project "$project"
  test ! -e "$out/Persistence"
  dotnet new crm-dbcontext --module StockItems2 -o "$out/Persistence"
  test -f "$out/Persistence/StockItems2DbContext.cs"
  feature="$out/Features/GetStockSummary"
  test ! -e "$feature"
  dotnet new crm-read --module StockItems2 -n GetStockSummary -o "$feature"
  test -f "$feature/GetStockSummaryQuery.cs"
  guarded="$out/Features/GetStockDetails"
  test ! -e "$guarded"
  dotnet new crm-read --guarded --module StockItems2 -n GetStockDetails -o "$guarded"
  test -f "$guarded/GetStockDetailsQuery.cs"
  action="$out/Features/AdjustStock"
  test ! -e "$action"
  dotnet new crm-command --module StockItems2 -n AdjustStock -o "$action"
  test -f "$action/AdjustStockCommand.cs"
  dotnet build "$project" -c Release
)
```

Authorization, metadata registration, entity mappings, migrations and further test generation remain separate GEN-01 work. Broader consistency checks across generated artifacts remain with GEN-02.
