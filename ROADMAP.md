# OpenNexus development roadmap

Last updated: 2026-12-13.

This is the shared, living plan for this repository. Read it before planning work and update it in the same change as the work it tracks. Feature specifications describe contracts and implementation details; this file records current status, remaining work and priorities. README files provide the product/setup overview.

## Current focus

**INT-02 is complete**: human-managed tenant webhook subscriptions, recoverable encrypted signing keys, metadata-only HMAC notifications, atomic idempotent fanout and durable delivery/attempt/replay records. See [the specification](api/specs/webhooks.md).

**INT-03 is partial.** Tenant-scoped enqueue, claim and [transactional probe completion](api/specs/integration-jobs.md) are available. The local probe supports bounded retries, timeouts and tenant cancellation. User probes recheck current Directory access. AC-07 covers probe logs, audit, Outbox and webhook filtering. Explicit dispatch visits a bounded page of tenants in fresh scopes. Live leases support explicit renewal. Expired leases enter bounded backoff or terminal failure. Resume with worker scheduling and cursor persistence design. Cross-module search and application Redis caching also remain Planned.

Directory's tenants, profiles, memberships, roles, current database permissions and access-revocation tests already exist. Do not recreate that MVP when the user asks to continue Directory work.

## Status and update rules

- **Done**: the stated scope is implemented and its required checks passed. Link evidence/specifications; completion of an MVP does not mean every possible extension exists.
- **Partial**: a named part is available, with remaining gaps explicitly listed.
- **Planned**: no implementation has started. A recommendation alone does not change this status.
- **In progress**: authorized implementation is underway. Record the current scope and remaining steps.
- **Blocked**: identify the concrete dependency or missing decision and how work can resume.

Keep task IDs stable. At task start, read the relevant row and specification, check the code, and update the status for work actually started. When scope changes, update the item and specification. At completion, record the result, verification and remaining limitations. If interrupted or running out of budget, retain the incomplete status and leave an exact resume point; never mark unfinished work Done or commit a partial implementation because time/tokens are running out. Documentation-only tasks use documentation checks rather than an unnecessary application test run.

Keep this roadmap and future additions in English. Update it for each relevant implementation, review finding, user decision or reprioritization. Avoid copying detailed feature specifications or maintaining a competing backlog elsewhere.

## Original seven-stage plan

| Stage | Status | Available today | Remaining from the plan |
| --- | --- | --- | --- |
| 1. Directory & Access | Done — MVP | Tenants, issuer/subject profiles, memberships, roles, current permissions, revocation/isolation/Owner protection and optimistic versions (DIR-02) | Invitations and organization hierarchies are DIR-03 extensions |
| 2. Metadata & Custom Fields | Done — MVP | Entity/field registry, typed tenant definitions, validation, field grants, redaction, protected-value preservation, scalar filters and explicit entity-level operation capabilities | Defaults/calculated/unique fields and richer filters are META-03 extensions; per-record action decisions remain outside entity discovery |
| 3. Contacts & Activities | Done — MVP | Contacts linked to customers; tasks, notes, calls and meetings linked to a customer or contact, lifecycle, dates and Custom Fields | Broader timeline/assignment/reminder features are extensions |
| 4. Audit & reliable events | Done — MVP | Append-only audit metadata, transactional source Outbox, PostgreSQL-backed Wolverine inbox/outbox, RabbitMQ, retry, deduplication and replay; Directory and Customers optimistic versions complete | Before/after values and delivery monitoring/retention are AUD-02/AUD-03 extensions |
| 5. Sales | Done — MVP | Pipelines, stages, opportunities, values/customer/primary-contact links; additionally quotes, orders and idempotent conversion | Catalog pricing, payments, fulfillment, invoices and automation are SAL-03 extensions |
| 6. Integrations & search | Partial | Tenant API keys; signed outbound webhooks with durable retries/replay; job enqueue, leasing and local probe cancellation; reliable events/background workers; Redis provisioned | Hosted job worker, cross-module search and application Redis caching |
| 7. Module generators | Partial | English project skills and architecture tests are available | Actual project/module/feature templates and generators |

## Completed implementation baseline

| ID | Delivered scope | Evidence |
| --- | --- | --- |
| DIR-01 | Directory & Access MVP, external identity mapping, tenant access administration and immediate revocation on the next request | [Specification](api/specs/directory-access.md), [API/security tests](api/tests/OpenNexusApi.Tests/Integration/DirectoryAccessTests.cs) |
| DIR-02 | Version/expectedVersion for Directory roots, stale-edit/delete conflicts, profile creation semantics and migration/backfill, preserving access and audit invariants | [Specification](api/specs/directory-concurrency.md), [concurrency tests](api/tests/OpenNexusApi.Tests/Integration/DirectoryConcurrencyTests.cs), [domain tests](api/tests/OpenNexusApi.Tests/Unit/DirectoryVersionTests.cs) |
| CUST-01 | Customer versions and required expectedVersion for edits/deletes, stale conflicts, populated migration/backfill, protected Custom Fields, reference and audit preservation | [Specification](api/specs/customer-concurrency.md), [concurrency tests](api/tests/OpenNexusApi.Tests/Integration/CustomerConcurrencyTests.cs), [domain tests](api/tests/OpenNexusApi.Tests/Unit/CustomerVersionTests.cs) |
| META-01 | Entity metadata and tenant Custom Fields foundation | [Specification](api/specs/metadata-custom-fields.md) |
| META-02 | Explicit registered operations, current permission prerequisites, conditional grants, version locations and shared Domain lifecycle metadata | [Specification](api/specs/entity-capabilities.md), [API/security tests](api/tests/OpenNexusApi.Tests/Integration/EntityCapabilitiesTests.cs), [registry/domain tests](api/tests/OpenNexusApi.Tests/Unit/EntityOperationTests.cs) |
| CRM-01 | Contacts and Activities API with lifecycle, versions and customer/contact references | [Specification](api/specs/contacts-activities.md); commit `bfddb55` |
| AUD-01 | Transactional audit/source events and durable Wolverine/RabbitMQ delivery | [Specification](api/specs/audit-reliable-events.md); commit `61c9870` |
| SAL-01 | Pipeline/stage configuration, opportunities, quotes/orders, calculations, numbering and conversion | [Specification](api/specs/sales.md); commit `da1c811` |
| SAL-02 | One optional primary contact per opportunity, current lookup/filter grants, matching customer/tenant, restrictive reference FK and migration preservation | [Specification](api/specs/opportunity-contacts.md), [API/PostgreSQL tests](api/tests/OpenNexusApi.Tests/Integration/OpportunityContactsTests.cs), [domain tests](api/tests/OpenNexusApi.Tests/Unit/OpportunityContactTests.cs) |
| INT-01 | Tenant-scoped sponsored API keys, current bounded grants, one-time secrets/hash-only storage, expiry, versioned updates/rotation/revocation and secret-free audit | [Specification](api/specs/api-keys.md), [API/security tests](api/tests/OpenNexusApi.Tests/Integration/ApiKeySecurityTests.cs), [visibility/log tests](api/tests/OpenNexusApi.Tests/Integration/ApiKeyVisibilityTests.cs), [domain tests](api/tests/OpenNexusApi.Tests/Unit/ApiKeyDomainTests.cs) |
| INT-02 | Human-only webhook configuration/rotation, encrypted signing material, canonical metadata notifications, idempotent local fanout, bounded HTTP retries/history/replay and current sponsor/destination protection | [Specification](api/specs/webhooks.md), [API/security tests](api/tests/OpenNexusApi.Tests/Integration/WebhookSecurityTests.cs), [reliability tests](api/tests/OpenNexusApi.Tests/Integration/WebhookReliabilityTests.cs), [migration/log checks](api/tests/OpenNexusApi.Tests/Integration/WebhookVerificationTests.cs) |
| ARCH-01 | Module/Domain/public-contract dependency checks and reusable project instructions | [Architecture tests](api/tests/OpenNexusApi.Tests/Architecture/DependencyTests.cs), [skill catalog](api/AGENTS.md) |

Last verified application baseline: INT-02 (this change), 2026-12-13. Full Release suite: **499 passed, 0 failed, 0 skipped**, including 82 new webhook cases; Release build: zero warnings/errors; all eight EF model checks and all 16 project skill validations passed. Integrations migration `20261212224016_InitialWebhooks` and explicit tenant/source FKs/supporting index were generated/reviewed and applied only to the verified local Compose PostgreSQL. Populated migration/rollback preserves full existing Directory/Customers/audit row fingerprints. Generated SQL and populated migration/rollback were verified. Tests cover signed JWT/API-key/human boundaries, versions, tenant/foreign-source/detached-write protection, signatures, key purpose binding/log exclusion, current sponsor revocation, DNS/IP controls, rollback, duplicate fanout, concurrency, retries/replay, ambiguous remote acceptance, worker restart and actual RabbitMQ-to-webhook delivery. The build-required transitive Microsoft.Bcl.Cryptography dependency was patched to 10.0.16 with NuGet auditing retained; a patched runtime is installed. Local liveness/readiness/OpenAPI returned 200, anonymous business/key/webhook endpoints 401, and OpenAPI has seven safe webhook paths; these checks passed again on 2026-12-13 after Docker Desktop restart. The temporary smoke API was stopped; all three Compose dependencies remain healthy. English guides/examples/conventions and four existing skills updated. Subsequent documentation-only edits do not imply another application test run.

## Next implementation queue

The foundation queue, INT-01 and INT-02 are complete. Continue INT-03 in the integration queue below when explicitly requested. Entity-level capability discovery does not imply a per-record action engine, frontend, integrations, search or generators are already implemented.

## Integrations, search and generators

The completed API-key and webhook foundations are listed above. The queue tracks partial and planned work.

| ID | Status | Scope and completion criteria |
| --- | --- | --- |
| INT-03 | Partial | Typed probe enqueue, tenant-scoped idempotency, leased claim and atomic test effect with a durable receipt. Local attempts have bounded retries, timeouts and durable tenant cancellation. A separate human probe checks current Directory access. AC-07 verifies local log privacy and event filtering. Single-page dispatch visits each routed tenant once. Abandoned leases retry after 5 or 10 seconds from recovery. Explicit renewal preserves the attempt deadline. Worker scheduling and cursor persistence remain open. No public API. |
| SEARCH-01 | Planned | Authorized cross-module search over Customers, Contacts, Activities and Sales through public contracts/projections. Specify indexing, deletion/rebuild, pagination and field visibility. Test tenant isolation and permission revocation in both results and counts. |
| CACHE-01 | Planned | Application Redis caching with tenant-aware keys, bounded lifetime and mutation invalidation. Define what can safely be cached; avoid making current access revocation or field permissions depend on stale cache entries. |
| GEN-01 | Planned | Versioned dotnet templates/generation for module + pure Domain, feature requests/handlers, permissions, metadata, persistence and tests. Generate a sample that builds and respects current DDD/Wolverine/audit conventions. |
| GEN-02 | Planned | Extend existing architecture checks to generated output and consistency of newly scaffolded modules. Architecture tests already exist; this item covers generator-specific coverage. |

## Further extensions

These are separate from closing the original MVP gaps and require their own agreed scope.

| ID | Status | Candidate work |
| --- | --- | --- |
| PLATFORM-01 | Planned | API for non-secret tenant/platform settings, with explicit defaults, ownership, permissions and versions. Current appsettings/environment configuration and module-specific settings are not a general settings API. |
| DIR-03 | Planned | User invitations and organization hierarchies within a tenant; keep sign-in/password handling at the external OIDC provider. |
| CRM-02 | Planned | Unified customer/contact/opportunity activity timeline; assignees, reminders, recurring activities and calendar integration. |
| META-03 | Planned | Custom Field defaults, calculated/unique values, fieldsets, range/combined filters and sorting; specify migrations/backfills and visibility semantics as needed. |
| AUD-02 | Planned | Optional before/after business history with explicit field masking and retention rules. Current audit intentionally stores changed property names, not old/new values. |
| AUD-03 | Planned | Operational monitoring, delivery alerts, retention/archival and privileged inspection of failed deliveries; preserve the distinction between Queued and Received. |
| SAL-03 | Planned | Product/catalog pricing, payments, fulfillment, invoices, FX, public quote acceptance and deliberate opportunity/document automation. Current supplied-tax arithmetic is not an invoicing/tax-determination engine. |
| UI-01 | Planned | Angular frontend, shared forms/tables and dashboards consuming the API and metadata. |
| OPS-01 | Planned | Deployment pipeline, telemetry, generated API clients and deployment-specific identity-provider setup. |

## Recent updates

| Date | Change | Verification / resume point |
| --- | --- | --- |
| 2026-12-08 | SAL-01 delivered and committed as `da1c811` | 211 Release tests, seven EF model checks, local migration and API smoke; see Sales specification |
| 2026-12-08 | Created this shared roadmap and linked it from agent instructions/README files | Markdown links/fences, task-ID uniqueness and Git whitespace validated. Application tests not rerun (documentation only). Next recommended implementation: DIR-02; not started |
| 2026-12-08 | DIR-02 completed: Directory optimistic concurrency, first-profile contract, safe provisioner target read and migration/backfill | 248 Release tests, clean Release build, seven EF model checks, local migration and API/OpenAPI smoke passed. English docs/examples updated. Next recommended implementation: CUST-01; not started |
| 2026-12-09 | CUST-01 completed: Customers optimistic concurrency, flat edit contract, versioned deletes and preserved Custom Fields/reference/audit behavior | 279 Release tests (31 new cases), clean build, seven EF checks, populated backfill, local migration and API/OpenAPI smoke passed. English docs/examples updated. Next recommended implementation: SAL-02; not started |
| 2026-12-09 | SAL-02 completed: optional primary opportunity contact, authorized filter, customer/tenant matching and database deletion/reparenting protection | 319 Release tests (40 new cases), clean build, seven EF checks, 16 skills, populated migrations/rollback and local migration/API smoke passed. Next recommended implementation: META-02; not started |
| 2026-12-09 | META-02 completed: 34 operations for six entities, scoped permission flags, conditional prerequisites and Domain-backed lifecycle/version declarations | 377 Release tests (58 new cases), clean build, seven EF checks, 16 skills and local API/OpenAPI smoke passed. No migration needed. Next recommended implementation: INT-01; not started |
| 2026-12-09 | INT-01 completed: sponsored machine API keys with scoped current access, hash-only credentials, expiry and versioned rotation/revocation | 417 Release tests (40 new cases), clean build, seven EF checks, 16 skills, populated migration/rollback, verified local migration and API/OpenAPI smoke passed. Next recommended implementation: INT-02; not started |
| 2026-12-13 | INT-02 completed: sponsored outbound webhook subscriptions, encrypted signing secrets, HMAC metadata notifications and durable delivery/retries/inspection/replay | 499 Release tests (82 new cases), clean build, eight EF checks, 16 skills, populated migration/rollback, verified local migration and API/OpenAPI smoke passed. Required cryptography dependency patched. Next recommended implementation: INT-03; not started |
| 2026-12-13 | Proposed INT-03 contract and acceptance criteria | Documentation only. Resume with the tenant-scoped job model, enqueue/claim and AC-01/AC-02; no application tests rerun for this change. |
| 2026-12-13 | INT-03 partial — [tenant jobs](api/specs/integration-jobs.md), typed enqueue, idempotency, due and expired lease claims, additive migration `20261213131551_IntegrationJobs` | Clean Release build, Integrations EF model check and SQL review, 12 targeted Release tests passed including [AC-01 through claim and AC-02](api/tests/OpenNexusApi.Tests/Integration/IntegrationJobTests.cs), domain, architecture and populated migration rollback. Resume with the atomic test effect, receipt and completion. Execution, retries, cancellation and public API remain outside this slice. |
| 2026-12-13 | CUST-01 extension for WEB-09 implemented — [PUT /api/customers/{id}/basic-details](api/specs/customer-concurrency.md) preserves all stored custom fields under the versioned row lock. No migration. | Clean Release build and 97 focused tests passed including PostgreSQL, signed HTTP, metadata and OpenAPI. A separate test against 2f93dcc returned 404 without writes. Use only the new route for WEB-09, with no fallback to full PUT. |
| 2026-12-13 | INT-03 partial — [transactional probe completion](api/specs/integration-jobs.md) with tenant/job receipt, lease verification and terminal Succeeded state | Clean Release build, 16 focused tests passed, Integrations EF model check and SQL review. PostgreSQL tests covered concurrent completion, stale leases, rollback, tenant isolation and populated migration up/down/up. Downgrade refuses completed jobs. Resume with bounded execution failures and timeouts. Cancellation, dispatcher and current access checks remain open. |
| 2026-12-13 | INT-03 partial — [AC-04 local probe attempts](api/specs/integration-jobs.md) with a cooperative timeout, bounded retry scheduling and terminal failure codes | Clean Release build, 25 focused tests passed including [attempts](api/tests/OpenNexusApi.Tests/Integration/IntegrationJobAttemptTests.cs) and populated PostgreSQL migration up/down/up. Integrations EF model check and SQL review passed. Downgrade refuses pending retries or failed jobs. Resume with AC-05 cancellation. No dispatcher or production handler. |
| 2026-12-13 | INT-03 partial — [AC-05 tenant cancellation](api/specs/integration-jobs.md) for pending and running probes, local cooperative signalling and final locked lease check | Clean Release build, 34 focused tests passed including [both commit orders and missed signals](api/tests/OpenNexusApi.Tests/Integration/IntegrationJobCancellationTests.cs), PostgreSQL migration up/down/up and downgrade refusal for cancelled jobs. Integrations EF model and SQL reviewed. Resume with AC-06 current access checks. No HTTP or dispatcher. |
| 2026-12-13 | INT-03 partial — [AC-06 user probe](api/specs/integration-jobs.md) with verified human attribution and current Directory grants checked before execution and again before commit | Clean Release build, 45 focused tests passed including [signed Wolverine and PostgreSQL access checks](api/tests/OpenNexusApi.Tests/Integration/IntegrationJobAccessTests.cs), migration up/down/up and safe downgrade refusal. Integrations EF model and SQL reviewed. Only the test host registers the grant. Resume with AC-07 log verification. |
| 2026-12-13 | INT-03 partial — AC-07 [probe log privacy](api/tests/OpenNexusApi.Tests/Integration/IntegrationJobLogTests.cs) and [audit, Outbox and webhook filtering](api/tests/OpenNexusApi.Tests/Integration/IntegrationJobEventTests.cs) | Clean Release build, 142 focused tests passed and no pending Integrations EF model changes. No runtime or schema changes. Resume with bounded tenant routing for worker dispatch. |
| 2026-12-14 | INT-03 partial — [bounded tenant routing](api/specs/integration-jobs.md) for due jobs and expired leases | Clean Release build, 144 focused tests passed including [PostgreSQL routing checks](api/tests/OpenNexusApi.Tests/Integration/IntegrationJobRoutingTests.cs). No pending Integrations EF model changes. Reviewed the access plan on synthetic data. Resume with bounded dispatch in fresh tenant scopes. |
| 2026-12-14 | INT-03 partial — [explicit single-page dispatch](api/specs/integration-jobs.md) with one claim opportunity per tenant | Clean Release build, 147 focused tests passed including [cursor, revocation and shutdown recovery](api/tests/OpenNexusApi.Tests/Integration/IntegrationJobDispatchTests.cs). No pending Integrations EF model changes. Resume with lease renewal. No hosted worker or production effect. |
| 2026-12-14 | INT-03 partial — [abandoned-lease backoff](api/specs/integration-jobs.md) with a persisted deadline and no immediate replacement | Clean Release build, 149 focused tests passed. [PostgreSQL migration checks](api/tests/OpenNexusApi.Tests/Integration/IntegrationJobMigrationTests.cs) covered populated upgrade, rollback, reapplication and transactional downgrade refusal during backoff. Integrations EF model and SQL checked. Resume with lease renewal. |
| 2026-12-14 | INT-03 partial — [explicit lease renewal](api/specs/integration-jobs.md) under a tenant row lock with expiry fencing | Clean Release build, 155 focused tests passed, then 33 job tests passed after adding the second [lock boundary case](api/tests/OpenNexusApi.Tests/Integration/IntegrationJobRenewalTests.cs). No pending Integrations EF model changes. No heartbeat or hosted worker. Resume with worker scheduling and cursor persistence design. |
