# OpenNexusApi

OpenNexusApi is a modular CRM backend built with .NET 10. It provides shared infrastructure for business modules and project instructions that help AI agents extend the application consistently.

The current implementation includes **Customers**, **Contacts**, **Activities**, **Sales**, **Directory & Access**, and **Metadata & Custom Fields**. The frontend and additional CRM modules are planned.

Current status, remaining gaps and the next implementation queue: [development roadmap](ROADMAP.md). Update this shared plan alongside each relevant change.

## Implemented features

### Platform

- ASP.NET Core Minimal API, a modular monolith, and vertical slices.
- DDD aggregate roots, value objects and domain policies in isolated Domain projects.
- CQRS through **Wolverine**, using typed inline command/query invocation and convention-based handlers.
- Shared Wolverine middleware for authorization and **FluentValidation**, including direct calls outside HTTP.
- Automatic discovery of `OpenNexus.Modules.*.dll` modules implementing `IModule`.
- EF Core and PostgreSQL, with a separate DbContext, schema and migration history per module.
- External JWT authentication and tenant-scoped API keys, with current database-backed permissions.
- Tenant query filters, write checks and tenant-aware UPDATE/DELETE concurrency predicates.
- Problem Details responses, input validation, UTC audit timestamps and OpenAPI in Development.
- Liveness and readiness endpoints; readiness checks database connectivity and pending migrations.
- Append-only audit and a transactional source Outbox across all seven modules, with PostgreSQL-backed Wolverine delivery through RabbitMQ and idempotent receipts.

### Customers

- Create, retrieve, update, list and delete customers.
- Pagination, status filtering and case-sensitive substring search by name or email.
- Name, email, phone and the `Lead`, `Active` and `Inactive` statuses.
- Additional JSONB data through `customFields`.
- Separate read/create/update/delete permissions and tenant isolation.
- Optimistic versions for edits and deletes, with stale requests returning 409 and no extra audit/events. See [CUST-01 contracts](api/specs/customer-concurrency.md).
- Aggregate methods validate changes without exposing public setters.

Example requests: [OpenNexusApi.http](api/src/Host/OpenNexusApi/OpenNexusApi.http).

### Contacts and Activities

- Contacts store people, email/phone, job title, active state and an optional customer link. [Basic edits](api/specs/contacts-activities.md#contact-basic-details) preserve that link and all Custom Fields.
- Activities support tasks, notes, calls and meetings with status, due/start/end times and an optional customer or contact target.
- Activity completion timestamps are server-owned; terminal activities can reopen to Planned.
- Both modules provide CRUD, paginated search, filters, versioned updates/deletes and separate operation permissions.
- Metadata, Custom Fields validation, field permissions, response redaction and scalar JSONB filters work for both entities.
- Public contract assemblies isolate cross-module lookups. Composite tenant foreign keys protect links and prevent deletion of referenced records.

Usage and examples: [backend guide](api/README.md#contacts-and-activities) and [ContactsActivities.http](api/src/Host/OpenNexusApi/ContactsActivities.http).

### Sales

- Configurable pipelines and ordered stages with probability, archival and versioned edits.
- Opportunities with estimated value/currency, expected close date and Open/Won/Lost lifecycle.
- Optional primary contact per opportunity, matching its customer and tenant, with authorized filtering and database protection against contact reassignment/deletion.
- Quotes and orders with manual service/product lines, discounts, supplied tax rates and server-calculated totals.
- Transactional per-tenant/type/year numbers, optimistic concurrency and protected commercial states.
- Atomic, idempotent conversion of an accepted quote to one order, including audit and source events.
- Metadata/Custom Fields, protected-value preservation, response redaction and scalar filters for opportunities, quotes and orders.
- Separate operation permissions and tenant-aware foreign keys; integration uses the public Customers contract.

Usage, lifecycle and limits: [Sales guide](api/README.md#sales), [Sales.http](api/src/Host/OpenNexusApi/Sales.http), [specification](api/specs/sales.md).

### Directory & Access

- Tenants representing organizations using the CRM, separate from customer records.
- User profiles identified by the exact `(issuer, subject)` pair.
- Membership in multiple tenants and a list of the current user's active tenants.
- Tenant-specific roles, role assignments and a module permission catalog.
- Immediate access revocation on the next request after a role, membership or tenant change.
- Explicit administrator configuration for tenant provisioning and restoration.
- Atomic creation of a tenant, its Owner role and the creator's membership.
- Protection against cross-tenant role assignment, privilege escalation and removal of the last active Owner.
- Transactional tenant locking for concurrent administrative changes.
- Optimistic versions for tenants, profiles, roles and memberships; stale edits/deletes return 409 without extra audit or events. See [DIR-02 contracts](api/specs/directory-concurrency.md).

The API validates external JWTs; it does not store passwords or issue tokens. JWT `permission` and `role` claims do not grant application access. Current permissions come from the Directory database.

Setup and examples: [backend guide](api/README.md) and [Directory.http](api/src/Host/OpenNexusApi/Directory.http).

### Integration API keys

- Human administrators issue, scope, rotate and revoke tenant-specific machine credentials.
- Secrets are shown once; only SHA-256 digests of random 256-bit credentials are stored.
- Effective permissions intersect configured scopes, the issuing member's current grants and explicitly eligible operations. Keys never become Owner.
- Mandatory expiry, optimistic versions, tenant isolation and secret-free audit/source events.
- Rotation, revocation and sponsor/tenant access changes take effect on the next request.

See the [API keys guide](api/README.md#api-keys), [specification](api/specs/api-keys.md) and [HTTP examples](api/src/Host/OpenNexusApi/ApiKeys.http). Human callers can use [Customer and Contact name search](api/specs/cross-module-search.md#opennexusweb-contract).

### Outbound webhooks

- Human-managed tenant subscriptions for six business entities, with versioned updates, disable/enable and signing-secret rotation.
- Minimal change notifications without business field values, sent with HMAC-SHA256 signatures and stable event/delivery IDs.
- Transactional fanout receipts, durable delivery/attempt history, bounded retries and authorized replay.
- Current sponsor access checks, encrypted signing material and HTTPS destination controls against internal-network requests.

See the [webhooks guide](api/README.md#outbound-webhooks), [specification](api/specs/webhooks.md) and [HTTP examples](api/src/Host/OpenNexusApi/Webhooks.http).

### Metadata & Custom Fields

- Code-registered entity metadata for future dynamic forms, starting with `customers.customer`.
- Operation discovery for six registered entities, with current permission flags, conditional prerequisites, version inputs and Domain-backed status transitions; see [META-02](api/specs/entity-capabilities.md).
- Tenant-specific field definitions with labels, descriptions, display order and validation settings.
- Text, integer, decimal, boolean, ISO date, single choice and multiple choice types.
- Required fields, text length, numeric bounds and configured choices validated on customer writes.
- Field read/write permissions, response redaction and preservation of protected values during updates.
- Versioned definition edits and archival without deleting stored customer values.
- One scalar equality filter per Customers query, backed by a PostgreSQL JSONB GIN index.
- Transactional schema locks coordinate definition changes with customer writes.
- Legacy JSON data remains available; adding a definition enables validation of new and changed keys.

API setup, lifecycle rules and examples: [Custom Fields guide](api/README.md#metadata-and-custom-fields), [Metadata.http](api/src/Host/OpenNexusApi/Metadata.http).

## Architecture

```text
HTTP endpoint
  -> Wolverine IMessageBus.InvokeAsync<TResponse>
  -> Authorization middleware
  -> Sequential FluentValidation
  -> Application handler
  -> Domain aggregate/policy + module persistence
```

Each module is a bounded context. Its Domain project depends only on the shared `OpenNexus.Platform.Domain` kernel and BCL. Domain code has no HTTP, EF Core, FluentValidation or Wolverine dependencies. Application handlers coordinate persistence, transactions and events; business rules stay in aggregate methods and policies.

Module DbContexts act as units of work. EF configuration maps encapsulated state without changing the existing database columns. Read-only navigation properties support module-local queries; aggregate methods mutate only their own state and children.

## Repository layout

```text
OpenNexusApi/
  AGENTS.md
  .agents/skills/                  # 16 project skills in English
  api/
    OpenNexusApi.slnx
    compose.yaml
    src/
      Host/OpenNexusApi/           # HTTP host and Wolverine configuration
      Platform/
        OpenNexus.Platform.Domain/
        OpenNexus.Platform.Application/
        OpenNexus.Platform.Core/
        OpenNexus.Platform.Persistence/
        OpenNexus.Platform.Security/
        OpenNexus.Platform.MultiTenancy/
        OpenNexus.Platform.Events/
      Modules/
        Customers/
          Domain/                 # Separate pure Domain project
          Features/               # Commands, queries, handlers and HTTP adapters
          Contracts/
          Persistence/
        Directory/                # Same module boundaries
        Metadata/                 # Definitions, metadata API and field validation
        Contacts/                 # People and customer links; public lookup contract
        Activities/               # Tasks, notes, calls and meetings
        Sales/                    # Opportunities, quotes and orders
        Integrations/             # Webhook subscriptions and durable HTTP delivery
    tests/OpenNexusApi.Tests/
    specs/
```

SDK selection is in `api/global.json`, common build settings in `api/Directory.Build.props`, and package versions in `api/Directory.Packages.props`.

## Local development

Requirements: a .NET 10 SDK matching `global.json`, and Docker Desktop using Linux containers.

Open [OpenNexusApi.slnx](api/OpenNexusApi.slnx) in Visual Studio, set `OpenNexusApi` as the startup project, choose the **http** profile and press **F5**. Before starting the API, the profile starts PostgreSQL, Redis and RabbitMQ and waits for their health checks.

Once the host starts, open [Swagger UI](http://localhost:5080/swagger) in your browser. Expand an operation to inspect its parameters, request and response schemas. The viewer is read-only. See the [CLI setup](api/README.md) for local dependencies and database setup.

On Windows, the application attempts to start Docker Desktop from its default installation path if the engine is unavailable. Opening the solution alone does not start containers. The **http (bez Dockera)** profile runs only the API.

| Service | Local address |
| --- | --- |
| API | `http://localhost:5080` |
| Swagger UI in Development | [http://localhost:5080/swagger](http://localhost:5080/swagger) |
| OpenAPI JSON in Development | `http://localhost:5080/openapi/v1.json` |
| PostgreSQL | `localhost:5433`, database `opennexus` |
| Redis | `localhost:6379` |
| RabbitMQ AMQP | `localhost:5673` |
| RabbitMQ management UI | `http://localhost:15673` |

Dependency ports bind to `127.0.0.1` and all three services use persistent volumes. Containers remain running when debugging stops. Run `docker compose stop` from `api` to stop them.

### First run

From the repository root, run these PowerShell commands:

```powershell
cd api
docker compose up -d --wait
dotnet restore
dotnet tool restore
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet ef database update --project src/Platform/OpenNexus.Platform.Persistence --startup-project src/Host/OpenNexusApi --context OperationsDbContext
dotnet ef database update --project src/Modules/Directory --startup-project src/Host/OpenNexusApi --context DirectoryDbContext
dotnet ef database update --project src/Modules/Customers --startup-project src/Host/OpenNexusApi --context CustomersDbContext
dotnet ef database update --project src/Modules/Metadata --startup-project src/Host/OpenNexusApi --context MetadataDbContext
dotnet ef database update --project src/Modules/Contacts --startup-project src/Host/OpenNexusApi --context ContactsDbContext
dotnet ef database update --project src/Modules/Activities --startup-project src/Host/OpenNexusApi --context ActivitiesDbContext
dotnet ef database update --project src/Modules/Sales --startup-project src/Host/OpenNexusApi --context SalesDbContext

dotnet ef database update --project src/Modules/Integrations --startup-project src/Host/OpenNexusApi --context IntegrationsDbContext
dotnet run --project src/Host/OpenNexusApi --launch-profile http
```

Migrations are applied explicitly, outside application startup. Apply Operations first, then all seven module contexts in the order shown: Contacts references Customers, and Activities references Customers/Contacts through tenant-aware foreign keys. New module migrations create their own tables and indexes; existing customer values are retained.

Before using business endpoints, [configure the first administrator and create a tenant](api/README.md#first-administrator-and-tenant). Human access requires a valid JWT, an active tenant, active membership and the relevant role permissions. Machine access uses an issued API key and its current bounded sponsor grants.

## API endpoints

| Method | Path | Purpose |
| --- | --- | --- |
| GET | `/health/live` | Host liveness |
| GET | `/health/ready` | Database connectivity and migrations |
| GET | `/api/modules` | Module registry for an active tenant member |
| GET / PUT | `/api/me` | Current profile/access and profile updates |
| GET / POST | `/api/tenants` | Own tenant list / administrator provisioning |
| GET / PUT | `/api/tenants/{id}` | Own tenant details / tenant administration |
| GET | `/api/permissions` | Permission catalog for role administrators |
| GET / POST | `/api/roles` | List / create tenant roles |
| GET / PUT / DELETE | `/api/roles/{id}` | Read / update / delete an unused role |
| GET / POST | `/api/memberships` | List / create tenant memberships |
| GET / PUT | `/api/memberships/{id}` | Read / change membership access |
| GET / POST | `/api/webhooks` | Human-only subscription listing / issuance |
| GET / PUT | `/api/webhooks/{id}` | Safe configuration / versioned update |
| POST | `/api/webhooks/{id}/rotate` | One-time signing-secret rotation |
| GET | `/api/webhooks/event-types`, `/api/webhooks/deliveries`, `/api/webhooks/deliveries/{id}` | Scoped event catalog and delivery inspection |
| POST | `/api/webhooks/deliveries/{id}/retry` | Versioned replay of failed/suspended delivery |
| GET / POST | `/api/api-keys` | Human-only key listing / issuance |
| GET / PUT | `/api/api-keys/{id}` | Safe metadata / versioned scope update |
| GET | `/api/api-keys/permissions` | Eligible permissions held by the human administrator |
| POST | `/api/api-keys/{id}/rotate`, `/api/api-keys/{id}/revoke` | Versioned rotation / terminal revocation |
| GET / POST | `/api/customers` | List / create customers |
| GET / PUT / DELETE | `/api/customers/{id}` | Read / update / delete a customer |
| GET / POST | `/api/contacts` | List / create contacts |
| GET / PUT / DELETE | `/api/contacts/{id}` | Read / versioned update / delete a contact |
| GET / POST | `/api/activities` | List / create activities |
| GET / PUT / DELETE | `/api/activities/{id}` | Read / versioned update / delete an activity |
| GET / POST | `/api/sales/pipelines`, `/api/sales/opportunities`, `/api/sales/quotes`, `/api/sales/orders` | List / create Sales records |
| GET / PUT / DELETE | `/api/sales/{resource}/{id}` | Read / versioned update / permitted delete |
| POST | `/api/sales/{resource}/{id}/status` | Opportunity / quote / order lifecycle |
| POST | `/api/sales/quotes/{id}/convert` | Convert an accepted quote to one order |
| GET | `/api/audit`, `/api/audit/{id}`, `/api/audit/me` | Tenant audit or own global identity history |
| GET | `/api/events`, `/api/events/{id}` | Delivery state |
| POST | `/api/events/{id}/retry` | Replay an unreceived queued/failed event |
| GET | `/api/metadata/entities`, `/api/metadata/entities/{entityType}` | Readable entity and form metadata |
| GET | `/api/metadata/entities/{entityType}/operations` | Operation definitions, current permission prerequisites and lifecycle/version metadata |
| GET / POST | `/api/custom-field-definitions` | List / create tenant field definitions |
| GET / PUT / DELETE | `/api/custom-field-definitions/{id}` | Read / versioned update / archive a field |

## Audit and reliable events

All module writes persist audit metadata and a source event atomically with the business record. Audit identifies the actor, entity, UTC time, operation, changed property names and correlation ID; it stores no business field values. PostgreSQL rejects updates/deletes of audit entries. Tenant history requires `audit.read`; `/api/audit/me` shows only global entries attributed to the authenticated issuer/subject.

A background relay hands source events to Wolverine's PostgreSQL durable outbox. RabbitMQ delivers them through a durable inbox; the receiver deduplicates by stable source event ID. `events.read` exposes delivery status and `events.retry` permits replay after fixing delivery failures. Broker downtime does not fail an already committed business write. Registered webhook subscribers commit durable local deliveries before the source becomes Received; actual HTTP success is tracked separately in webhook delivery history. See [setup, statuses and operational commands](api/README.md#audit-and-reliable-events) and the [specification](api/specs/audit-reliable-events.md).

## Verification

Run from `api`:

```powershell
dotnet build OpenNexusApi.slnx
dotnet test OpenNexusApi.slnx
```

Tests cover domain invariants without a database, direct Wolverine authorization/validation, API behavior, JWT signatures, API-key scope/expiry/rotation, secret exclusion, revocation, tenant isolation, PostgreSQL foreign keys, concurrent Owner protection, custom value types, field permissions, JSONB filters and schema locks. Integration tests create their own PostgreSQL and RabbitMQ containers through Testcontainers. Architecture tests check project boundaries and domain assembly dependencies.

## AI-assisted development

Start with [AGENTS.md](AGENTS.md) and the [backend conventions and skill catalog](api/AGENTS.md). The repository contains **16 project skills in English**, including [crm-ddd](.agents/skills/crm-ddd/SKILL.md) and [crm-wolverine](.agents/skills/crm-wolverine/SKILL.md), and a [feature specification template](api/specs/_template.md).

Skills cover specifications, DDD, Wolverine, Sales, modules, entities, CRUD, permissions, subscribers, search, workflows, integrations, pages, widgets, tests and review. Instructions for future features do not imply those engines already exist.

## Planned work and current limitations

- Further Sales features: product catalog/pricing, payments, fulfillment, invoices, FX, public quote links and automation between opportunities/documents.
- Activity assignees, reminders, recurrence, calendar integration and additional business modules.
- Angular frontend, shared forms/tables and dashboards.
- Further Custom Fields features: defaults, calculated/unique values, range queries, multiple combined filters, sorting and cross-module search.
- User invitations, organization hierarchies within a tenant and deployment-specific identity-provider setup.
- General integration jobs, Redis application caching and specific external integration subscribers; Redis is provisioned but unused.
- Public cross-module search beyond the [Customer and Contact panel](api/specs/cross-module-search.md#opennexusweb-contract), OpenSearch/pgvector, workflows and UI extension slots.
- Further generators beyond the [local module, query, command, metadata and test templates](api/specs/module-template.md), OpenSpec tooling, OpenTelemetry/Grafana, NSwag clients and Playwright UI tests.

Change delivery is at least once. The initial asynchronous subscriber records an idempotent receipt; external effects need their own transactional receipt and idempotency key. Retention/archival policies and a cross-tenant operations dashboard remain deployment work. Automatic EF transaction middleware is intentionally disabled: existing business transactions include audit and source events through SaveChanges.

Design documents: [platform foundation](api/specs/platform-foundation.md), [Directory & Access](api/specs/directory-access.md), [Contacts & Activities](api/specs/contacts-activities.md), [Sales](api/specs/sales.md), [Metadata & Custom Fields](api/specs/metadata-custom-fields.md), [DDD refactor](api/specs/ddd-refactor.md), [Wolverine refactor](api/specs/wolverine-refactor.md), [local infrastructure](api/specs/local-infrastructure.md), and [AI development](api/specs/ai-development.md).
