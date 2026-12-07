# DDD, CQRS and validation refactor

Status: completed

Historical implementation record: the original refactor used Mediator. Application execution has since moved to [Wolverine](wolverine-refactor.md); follow that specification and the current skills for dispatch and middleware.

## Scope

Refactor the existing Directory and Customers bounded contexts. Add a reusable `crm-ddd` skill, a shared domain kernel, isolated Domain projects, application commands/queries through Mediator, and FluentValidation pipeline behaviors. Translate both root and backend README files to English and describe the resulting architecture.

Preserve endpoint paths, DTO shapes, status semantics, JWT validation, database-backed access, tenant isolation, local Docker startup and the existing schema/data. This is not a new identity provider, frontend, messaging transport or generic platform rewrite.

## Boundaries

- `OpenNexus.Platform.Domain`: pure domain primitives, typed business failures and basic value rules; no framework or external package references.
- Each module's `Domain` project contains its aggregate roots, value objects and domain policies. Directory roots are Tenant, UserProfile, Role and Membership; MembershipRole belongs to Membership. Customer is the Customers root.
- Module `Features` hold application requests and handlers, their validators, and thin HTTP adapters. Handlers use their module's persistence as the unit of work. Domain has no knowledge of persistence, Mediator, claims or HTTP.
- `OpenNexus.Platform.Application` provides scoped current-user access and mediator authorization/validation behaviors. The host generates and registers Mediator using referenced message/handler assemblies.

## Invariants and consistency

Factories reject invalid values; normal callers cannot mutate identifiers, tenant IDs, Owner flags, audit fields or child collections. External identity is compared by issuer and subject, with validation at value-object creation.

Role and membership grant policies remain tenant-bound. A system Owner role cannot be edited or deleted. Changing membership access checks both current and requested roles and preserves the last active Owner. The application obtains other-owner and assignment facts under the tenant row lock before applying domain behavior. Tenant updates re-check the locked tenant state so an in-flight non-provisioning request cannot reactivate it.

FluentValidation runs before handlers, including direct sends through Mediator. HTTP policy checks remain, and the mediator also verifies request-level identity/membership/permission requirements. Domain invariants are independently testable without either pipeline or database.

## Compatibility and migration

The refactor keeps PostgreSQL column names and data. Domain encapsulation may require an EF metadata migration/snapshot update; review generated SQL and do not rewrite applied migrations. Run model-consistency checks for both contexts. Existing JWT permission claims still do not grant rights, and the in-process event bus retains its existing delivery limitations.

## Acceptance criteria

1. The `crm-ddd` skill is linked from shared instructions; existing module/entity/CRUD guidance agrees with the new pattern.
2. Domain assemblies have no dependencies on ASP.NET Core, EF, FluentValidation or Mediator.
3. Aggregate behavior protects Owner, grant scope, membership changes and customer validity without public setters or writable child collections.
4. Business endpoints dispatch typed commands/queries; application handlers return DTOs/results without HTTP objects.
5. Mediator authorization and FluentValidation protect direct sends as well as HTTP requests, with scoped lifetimes.
6. Existing API/security/concurrency tests continue to pass; add focused domain and pipeline tests.
7. Both README files are English; configuration, bootstrap and endpoint documentation remain accurate.
8. Build, tests, migration/model checks, skill validation and documentation-link checks pass.

## Results

- Added `crm-ddd` and aligned the existing module, entity, CRUD, specification, testing and review skills with DDD and the shared mediator pipeline. All 14 skills pass the official skill validator.
- Extracted the shared Domain kernel and separate Directory/Customers Domain projects. Aggregate factories, private state and domain methods protect business invariants. Architecture tests enforce both declared project dependencies and actual assembly references.
- Added Mediator 3.0.2 with scoped source-generated dispatch, application commands/queries, authorization and FluentValidation behaviors. HTTP adapters dispatch requests; direct sends enforce the same application access and validation rules.
- Translated both README files to English, documenting the implemented architecture, local infrastructure, first-administrator setup, API, tests and remaining limitations. Local Markdown links and code fences pass validation.
- `dotnet build OpenNexusApi.slnx --no-restore`: passed with zero warnings and errors.
- Full test suite: **62 passed, 0 failed, 0 skipped**, covering domain, architecture, direct mediator calls and API/PostgreSQL behavior. Testcontainers used the active Docker Desktop Linux named pipe through a session-only `DOCKER_HOST` override; the backend README documents this Windows setup.
- Both `has-pending-model-changes` checks passed. The two encapsulation migrations have empty Up/Down methods and preserve application tables/data. They were applied successfully to the verified local Compose PostgreSQL at `127.0.0.1:5433`.
- PostgreSQL, Redis and RabbitMQ report healthy in local Compose. Application Redis caching, RabbitMQ transport and reliable event delivery remain outside this refactor.
