# GEN-01 — Local module template v1

**Partial.** The repository-local [crm-module template](../templates/crm-module/.template.config/template.json) creates the smallest buildable module for an isolated copy of the API source layout. Its identity is `OpenNexus.Templates.Module.v1`. It inherits [shared build settings](../Directory.Build.props) and needs the repository SDK. No package is published.

## Contract

- Supply a fresh ASCII name of 1–48 characters beginning with an uppercase letter and continuing with letters or digits. Use a dedicated output directory. Check for case-insensitive directory and module ID collisions first. The template excludes the seven current module names and reserved device names. It cannot discover future collisions. Keep those exclusions current as modules are added.
- A rejected name produces no files. SDK 10.0.115 can still report success and create an empty output directory. Check the generated project before building. Never use `--force` to merge into existing output.
- The implementation references Platform.Core and its own Domain, excludes `Domain/**/*.cs` and provides a public parameterless [IModule](../src/Platform/OpenNexus.Platform.Core/Modules/IModule.cs) with a lowercase ID and empty registration methods. Domain starts empty and references only Platform.Domain. No example aggregate or data access is implied.
- There are no post-actions, host or solution edits, routes, permissions, feature handlers, persistence, migrations or generated tests. [Discovery](../src/Platform/OpenNexus.Platform.Core/Modules/ModuleExtensions.cs) requires a separate reviewed integration step. Keep the generated assembly outside host output.

## Isolated verification

From `api`, run the architecture suite with `dotnet test tests/OpenNexusApi.Tests -c Release --filter FullyQualifiedName~Architecture`. The [template test](../tests/OpenNexusApi.Tests/Architecture/ModuleTemplateTests.cs) uses a temporary CLI home and source tree, rejects invalid names by checking output, verifies project boundaries, builds the sample and checks the compiled module type and ID. The temporary tree is removed afterwards.

To inspect a sample manually, run these Bash commands from `api` after checkout. The scratch directory contains the CLI installation and output. Discard it when finished.

```bash
(
  set -eu
  scratch=$(mktemp -d)
  echo "$scratch"
  export HOME="$scratch" DOTNET_CLI_HOME="$scratch" NUGET_PACKAGES="$scratch/packages"
  git archive HEAD global.json Directory.Build.props Directory.Packages.props \
    src/Platform/OpenNexus.Platform.Core src/Platform/OpenNexus.Platform.Domain | tar -x -C "$scratch"
  dotnet new install "$PWD/templates/crm-module"
  cd "$scratch"
  out=src/Modules/StockItems2
  test ! -e "$out"
  dotnet new crm-module -n StockItems2 -o "$out"
  test -f "$out/OpenNexus.Modules.StockItems2.csproj"
  dotnet build "$out/OpenNexus.Modules.StockItems2.csproj" -c Release
)
```

Feature, authorization, metadata, persistence and test generation remain separate GEN-01 work. Broader consistency checks across generated artifacts remain with GEN-02.
