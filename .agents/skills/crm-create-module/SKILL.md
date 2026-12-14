---
name: crm-create-module
description: Create an OpenNexus backend business module with its own registration, data boundaries and endpoints within the modular monolith.
---

# Business modules

Read the [conventions](../../../api/AGENTS.md) and feature specification. Use [CustomersModule](../../../api/src/Modules/Customers/CustomersModule.cs) as a reference, adapting its scope to the new module's needs.

- Create `api/src/Modules/<Name>/OpenNexus.Modules.<Name>.csproj`. Use `Directory.Build.props` and central package versions; do not copy packages the module does not need.
- Extract `Domain/OpenNexus.Modules.<Name>.Domain.csproj`, referencing only `OpenNexus.Platform.Domain`. Exclude `Domain/**/*.cs` from the implementation project's compilation and reference the Domain project. Follow the modeling rules in [crm-ddd](../crm-ddd/SKILL.md).
- A public concrete `<Name>Module` class implements `IModule`, has a public parameterless constructor and a unique stable `Id`. Inject dependencies into the services it registers.
- Implement `RegisterServices(IServiceCollection, IConfiguration)` and `MapEndpoints(IEndpointRouteBuilder)`. Register DbContext, validators, policies and subscribers in the module.
- Use `Domain`, `Features`, `Contracts`, `Permissions` and `Persistence` directories; add other directories when they contain an implementation. A module with a database has its own schema, migration history and health check tagged `ready`.
- Add the project to `api/OpenNexusApi.slnx` and the references in `api/src/Host/OpenNexusApi/OpenNexusApi.csproj`. Discovery requires an `OpenNexus.Modules.*.dll` assembly in the host output; do not add module registration to `Program.cs`.
- The platform must not depend on the new module. Do not reference another module's implementation or Domain. Cross-module collaboration uses BCL-only `PublicContracts/OpenNexus.Modules.<Name>.Contracts.csproj` libraries, as in Customers/Contacts. Exclude `PublicContracts/**/*.cs` from implementation compilation. The dependency test permits Platform, the module's own Domain and these public contract projects; keep the boundary precise.
- Put public commands/queries and convention-based Wolverine handlers in Features, following [crm-wolverine](../crm-wolverine/SKILL.md). The host includes registered module assemblies in handler discovery; keep validator and permission registration in the module. Request execution and dependencies remain scoped. Declare access through the shared request base records; no Mediator/MediatR interfaces are needed.
- Module contexts inherit TenantDbContext, pass IAuditActor and call base.OnModelCreating. Audit and source Outbox participate in SaveChanges automatically; Operations owns the shared tables, excluded from module migrations. Apply Operations migrations first and follow the [delivery design](../../../api/specs/audit-reliable-events.md) for subscribers.
- If the module supports custom fields, register `EntityMetadata` and consume the Metadata contracts in Platform.Core. Follow Customers' locking, validation and redaction pattern; do not reference the Metadata implementation.

Verify module discovery, endpoint access and specification criteria, including tenant behavior. For entity, CRUD and permission changes, use the relevant instructions in the skill catalog. For the optional local `dotnet new crm-module` scaffold, follow [GEN-01](../../../api/specs/module-template.md). Generate into an isolated tree and verify the output before integration. The template creates only the module and Domain projects with an empty IModule implementation.
