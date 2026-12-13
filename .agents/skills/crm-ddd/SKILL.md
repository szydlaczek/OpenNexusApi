---
name: crm-ddd
description: Model and refactor OpenNexus backend features with DDD aggregates, domain policies, CQRS through Wolverine, and FluentValidation middleware. Use for business rules and application workflows, not documentation-only edits.
---

# DDD and application workflows

Read [backend conventions](../../../api/AGENTS.md), the feature specification, and [the DDD design](../../../api/specs/ddd-refactor.md). Follow [crm-wolverine](../crm-wolverine/SKILL.md) for request execution. Keep the modular monolith and vertical slices inside each bounded context.

- Treat Directory, Customers, Metadata, Contacts, Activities, Sales and Integrations as separate bounded contexts. Integrations owns WebhookSubscription and WebhookDelivery/attempt state; crypto, HTTP and current Directory access remain outside Domain. Sales owns Pipeline/stages, Opportunity, Quote and Order aggregates; follow [crm-sales](../crm-sales/SKILL.md) for its consistency and calculation rules. Their Domain projects depend only on `OpenNexus.Platform.Domain` and BCL. Keep HTTP, EF Core, dependency injection, FluentValidation, Wolverine and principal/claim handling outside Domain. Cross-module lookups use BCL-only public contract assemblies, never another module's Domain or implementation.
- Identify aggregate roots and the invariants each root owns before changing code. Use factories and intention-revealing methods; keep setters, child constructors and mutable collections private. Use value objects for identity or values whose equality and validity matter. Do not invent aggregates or repositories solely to match a pattern.
- Aggregate methods enforce invariants even when called without HTTP or a validator. FluentValidation checks request shape and application input; it does not replace domain rules. Shared rules should have a single maintained definition where practical.
- Cross-aggregate rules use domain policies and facts obtained by the application within the required consistency boundary. The last Owner rule needs current membership facts under the existing tenant transaction lock; a domain method alone cannot prevent concurrent demotions.
- HTTP endpoints bind DTOs, invoke a command/query through `Wolverine.IMessageBus.InvokeAsync<TResponse>`, and map the result. Application handlers coordinate current-user access, module persistence, transactions and events, then call aggregate behavior. Domain methods do not return `IResult`, status codes or DTOs.
- Every application request declares its access requirement. Shared Wolverine middleware authorizes before FluentValidation and also protects calls made outside HTTP. Keep message execution, DbContext and tenant access scoped. Validate EF-dependent validators sequentially.
- Preserve the current JWT/API-key/Directory access model and tenant filters. API keys are Directory aggregates with immutable sponsors, terminal revocation and optimistic versions; crypto generation/authentication stay outside Domain. Machine grants remain bounded by configured scopes, current sponsor access and explicit catalog eligibility. Tenant identity is assigned by trusted application context, not input DTOs. Do not bypass grant checks, last-Owner protection or revocation behavior during refactoring.
- Use module-owned DbContext as the unit of work where it fits. Add an aggregate-specific repository only when it gives a real boundary; do not introduce a generic CRUD repository across modules. Read projections can query persistence directly outside Domain.
- Translate typed domain/application failures at the HTTP boundary. Keep business identifiers and readable messages without exposing SQL or tokens.
- Preserve schema, API contracts and concurrency guarantees unless the task explicitly changes them. Verify EF model changes and generated SQL; never edit applied migrations to hide a model change.

Verify domain invariants with unit tests without a database, request validation through direct Wolverine invocations, and API/security/persistence behavior on PostgreSQL. Architecture tests should enforce the actual Domain dependency boundary. Keep existing integration tests as regression coverage.
