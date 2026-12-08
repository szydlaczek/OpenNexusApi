# Wolverine application dispatch refactor

> Current delivery foundation: [Audit and reliable events](audit-reliable-events.md) adds persistent audit and PostgreSQL-backed Wolverine Outbox/Inbox over RabbitMQ. Earlier exclusions below describe the original scope. Redis caching remains unimplemented.


Status: completed
Area: Platform.Application, HTTP host, Customers, Directory, Metadata and project skills.

## Goal and scope

Replace the existing Mediator dispatch with Wolverine for all current commands/queries and the module registry endpoint. Preserve routes, DTOs, response/status semantics, JWT validation, database-backed access, tenant isolation, domain boundaries and transaction/locking rules. Update project skills in English as requested.

Use Wolverine for inline request/response execution through `IMessageBus.InvokeAsync<TResponse>`. Discover convention-based public handlers from the actual registered module assemblies and host. Remove Mediator package references, handler interfaces, source generation and pipeline behaviors. Domain projects remain independent of messaging frameworks.

This refactor does not enable RabbitMQ transport, remote execution, durable inbox/outbox, automatic EF transactions or asynchronous execution of HTTP commands. The existing scoped in-process event bus retains its current behavior and limitations.

## Application and security boundaries

Retain typed IdentityRequest, MembershipRequest and PermissionRequest base records as application access declarations without depending on Mediator. Wolverine middleware must authorize before validating input, execute validators sequentially in the message scope, and reject failures before the handler runs. HTTP policies remain in force. Direct bus invocations must have the same protection; missing identity, inactive membership and missing database permission cannot bypass checks through a bus call.

All existing handler results are DTOs or operation outcomes. Use explicit response types for inline invocations so responses are not unintentionally published as cascading messages. Keep Custom Fields schema locks, tenant row locks and explicit saves/transactions in the handlers. No persistence model or database migration is expected.

## Acceptance and verification

1. All business endpoints and `/api/modules` execute through Wolverine and convention-discovered handlers across the host and all three modules.
2. No Mediator packages or interfaces remain in executable code. Pure Domain dependencies and module boundaries continue to pass architecture checks.
3. Middleware protects direct invocations, including authorization before validation, async validation, missing identity/permissions and Custom Fields validation.
4. The full existing API/PostgreSQL/security/concurrency suite passes; add focused tests for any changed middleware or execution semantics.
5. Build and EF model-consistency checks pass without new migrations.
6. English skills, README files and shared agent instructions document the actual Wolverine workflow, scope and reliability limits. Skill format and local references validate.

## Results

- Converted all 29 application handlers across Customers, Directory, Metadata and the host to Wolverine conventions. Endpoints await explicit typed `IMessageBus.InvokeAsync<TResponse>` calls, including nullable results. Mediator packages, interfaces, source generation and pipeline behaviors have been removed from executable code and resolved dependencies.
- Added WolverineFx 6.67.1 and the matching host runtime-compilation package. The host pins its application assembly and discovers handlers from registered module implementation assemblies, without a second module list.
- Added `ApplicationRequestPolicy` and closed generic authorization/FluentValidation middleware. Authorization precedes validation, and validators execute sequentially. EF contexts/options, current-user/access services, event bus and whole validator collections use explicit scoped service location while the global policy stays restrictive. Resolving validator collections as a whole preserves every registration exactly once and in order.
- `dotnet build OpenNexusApi.slnx --no-restore`: passed with zero warnings and errors.
- Full suite: **115 passed, 0 failed, 0 skipped**. Existing API, JWT, permission, tenant isolation, Owner concurrency, Custom Fields and schema-lock tests pass. Direct invocation tests verify authentication/access before validation and invalid data without writes. Additional tests verify async validator order, one shared DbContext through validation/persistence/events, and no duplicate customer write after a post-commit subscriber failure.
- All three EF `has-pending-model-changes` checks passed. No migrations or application data changes were required by this refactor.
- Added the English `crm-wolverine` skill and aligned DDD, CRUD, module, specification, testing, review and subscriber guidance. Updated shared agent instructions, skill catalogs and both English README files. All 15 skills pass the official validator; local links/code fences pass across 27 Markdown documents. Git whitespace validation passes with Windows line endings recognized.
- RabbitMQ transport, durable inbox/outbox, background command execution and automatic EF transaction middleware remain outside this refactor. The existing in-process event bus retains its post-save delivery limitations.

## Framework references

- [Wolverine inline invocation](https://wolverinefx.net/guide/messaging/message-bus.html)
- [Handler discovery](https://wolverinefx.net/guide/handlers/discovery)
- [Middleware conventions](https://wolverinefx.net/guide/handlers/middleware)
