# GEN-01 — Local module, query and command templates

**Partial.** The repository-local [crm-module template](../templates/crm-module/.template.config/template.json) creates the smallest buildable module for an isolated copy of the API source layout. Its identity is `OpenNexus.Templates.Module.v1`. It inherits [shared build settings](../Directory.Build.props) and needs the repository SDK. No package is published.

## crm-module contract

- Supply a fresh ASCII name of 1–48 characters beginning with an uppercase letter and continuing with letters or digits. Use a dedicated output directory. Check for case-insensitive directory and module ID collisions first. The template excludes the seven current module names and reserved device names. It cannot discover future collisions. Keep those exclusions current as modules are added.
- A rejected name produces no files. SDK 10.0.115 can still report success and create an empty output directory. Check the generated project before building. Never use `--force` to merge into existing output.
- The implementation references Platform.Core and its own Domain, excludes `Domain/**/*.cs` and provides a public parameterless [IModule](../src/Platform/OpenNexus.Platform.Core/Modules/IModule.cs) with a lowercase ID and empty registration methods. Domain starts empty and references only Platform.Domain. No example aggregate or data access is implied.
- There are no post-actions, host or solution edits, routes, permissions, feature handlers, persistence, migrations or generated tests. [Discovery](../src/Platform/OpenNexus.Platform.Core/Modules/ModuleExtensions.cs) requires a separate reviewed integration step. Keep the generated assembly outside host output.

## Read-only feature starter

Install [crm-read](../templates/crm-read/.template.config/template.json) separately and run it in a fresh feature directory inside the isolated module. Pass the exact module name via `--module` and an operation stem via `-n`, for example `GetStockSummary`. Both inputs follow the module name rules above. Verify the directory and namespace match manually. The template cannot inspect the enclosing project.

For this step, the scratch implementation project needs an explicit [Platform.Application](../src/Platform/OpenNexus.Platform.Application/Requests.cs) reference. The generator writes one file with a parameterless typed query, empty response and Wolverine handler. In the file name and source, `__FEATURE__` becomes the operation stem. In the namespace, `__MODULE__` becomes the module name. For example, `GetStockSummaryQuery` derives from `MembershipRequest<GetStockSummaryResponse>` and declares active tenant membership. Membership alone can include machine principals. The handler always throws `RequestAccessDeniedException`, including on direct invocation. Before allowing any read, specify actor eligibility, permission and record visibility, implement tenant scoping and test through a scoped bus. No endpoint, registration, grant, storage or post-action is generated.

## Command starter

[crm-command](../templates/crm-command/.template.config/template.json) uses the same module and operation naming rules as `crm-read`. Choose a distinct operation stem in a fresh feature directory. Its single file defines an empty input DTO, a typed command implementing `IHasInput<TInput>`, an empty outcome and a handler that always denies execution. The input contract supports the platform [input validation adapter](../src/Platform/OpenNexus.Platform.Application/RequestValidation.cs). The template registers no validators, routes or grants and performs no writes.

Membership is insufficient to authorize a write. Before replacing the denial, define actor eligibility and an operation-specific permission, enforce current tenant and record access, register input validation, and specify domain invariants, concurrency, transaction boundaries and audit requirements. Verify denial before validation, cross-tenant isolation, revocation, rollback and the authorized result through the scoped bus before connecting any caller.

## Isolated verification

From `api`, run the architecture suite with `dotnet test tests/OpenNexusApi.Tests -c Release --filter FullyQualifiedName~Architecture`. The [template test](../tests/OpenNexusApi.Tests/Architecture/ModuleTemplateTests.cs) uses a temporary CLI home and source tree, rejects invalid names by checking output, verifies project boundaries, builds the sample and checks the compiled module type and ID. It generates both features in the same module and checks the source tree for unintended writes after each step. It checks both compiled handler signatures and verifies denial on direct invocation. The second build runs the [isolated Wolverine probe](../tests/OpenNexusApi.Tests/Architecture/ReadProbe/Program.cs.txt) through a project reference to the generated module. The test removes its temporary tree afterwards.

### GEN-02 scoped dispatch

The test copies the probe into the temporary tree. Its console host pins discovery to the compiled module and uses the platform [request policy](../src/Platform/OpenNexus.Platform.Application/ApplicationRequestPolicy.cs). Each scoped bus invokes a generated query or command with its exact response type. Synthetic principals, tenant contexts and membership responses isolate the test from JWT validation and Directory. No broker, database or HTTP listener is needed. The module must map zero endpoints.

| Caller | Membership lookups | Expected denial |
| --- | --- | --- |
| Anonymous | 0 | Authentication required before the handler |
| Authenticated without a tenant | 0 | Access denied before the handler |
| Inactive member | 1 | Access denied before the handler |
| Active member without grants | 1 | Access denied inside the generated handler |

A returned response always fails the test. The probe distinguishes identical access exceptions by checking for the compiled handler type in the exception stack. For commands the probe alone registers an empty input validator and `AddInputValidation`. With a null input, inactive membership must cause access denial before validation. Active membership must cause a validation error before handler execution. With a present input, the table above applies.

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
    src/Platform/OpenNexus.Platform.Application | tar -x -C "$scratch"
  dotnet new install "$PWD/templates/crm-module"
  dotnet new install "$PWD/templates/crm-read" "$PWD/templates/crm-command"
  cd "$scratch"
  out=src/Modules/StockItems2
  test ! -e "$out"
  dotnet new crm-module -n StockItems2 -o "$out"
  test -f "$out/OpenNexus.Modules.StockItems2.csproj"
  project="$out/OpenNexus.Modules.StockItems2.csproj"
  dotnet build "$project" -c Release

  dotnet reference add src/Platform/OpenNexus.Platform.Application/OpenNexus.Platform.Application.csproj --project "$project"
  feature="$out/Features/GetStockSummary"
  test ! -e "$feature"
  dotnet new crm-read --module StockItems2 -n GetStockSummary -o "$feature"
  test -f "$feature/GetStockSummaryQuery.cs"
  action="$out/Features/AdjustStock"
  test ! -e "$action"
  dotnet new crm-command --module StockItems2 -n AdjustStock -o "$action"
  test -f "$action/AdjustStockCommand.cs"
  dotnet build "$project" -c Release
)
```

Authorization, metadata, persistence and test generation remain separate GEN-01 work. Broader consistency checks across generated artifacts remain with GEN-02.
