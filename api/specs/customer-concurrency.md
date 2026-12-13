# Customers optimistic concurrency (CUST-01)

Status: completed (2026-12-09).
Owner: Customers bounded context.

## Goal and scope

Prevent stale clients from silently overwriting or deleting customer records. Add optimistic versions while preserving schema/row locks, tenant predicates, protected Custom Fields, current grants, cross-module references and atomic audit/source events. No changes to sign-in, permissions, infrastructure startup, other module contracts or general CRUD abstractions are included.

## Contracts and flow

- POST /api/customers keeps CustomerInput unchanged. A new customer starts at version 1.
- Customer responses from create, get, list and update add version.
- PUT /api/customers/{id} keeps the existing flat name/email/phone/status/customFields fields and requires a positive expectedVersion. A separate UpdateCustomerInput reuses creation-value validation. A successful edit increments once, including identical submitted values or Custom Fields-only changes.
- PUT /api/customers/{id}/basic-details (`update-basic-details`) edits only name, email, phone and status. Send only name, email, phone, status and expectedVersion. Unknown properties including customFields (even {} or null) return 400. Under the same locks and version check, skip PrepareWrite and leave the stored document untouched even after grants change. Read still redacts the response. The ordinary PUT still replaces writable fields. Never fall back to it if this route is unavailable (404/405). This extension needs no migration.
- DELETE /api/customers/{id}?expectedVersion=... requires the current positive version. Existing reference constraints still return 409.
- Missing/null/non-positive/malformed versions return 400; stale versions return 409. Unknown or foreign IDs with valid input return 404. Missing identity/grants return 401/403 before validation. A stale record is checked before schema-dependent field validation, with no business values disclosed.
- This is an intentional request-contract change; there is no fallback to the current server version or automatic stale-write retry. Reload and resolve conflicts using the new version.

## Data, domain and application

Customer remains the aggregate root in the pure Customers Domain project. Creation validates through a private configuration method without consuming a version. Update and delete guards require an explicit expected version; invalid/stale changes do not mutate the root. Map required positive bigint Version as an EF concurrency token alongside TenantId. Expose version as read-only built-in entity metadata. Existing nested Custom Fields values are retained.

Wolverine requests declare their existing operation permissions. Middleware authorizes before FluentValidation, including direct IMessageBus calls. Endpoints only bind/invoke/map. No unversioned aggregate update remains.

PUT retains a transaction, shared EntitySchemaLocks advisory lock, tenant-qualified FOR UPDATE row lock, current schema loading, PrepareWrite preservation/validation, and response Read redaction. Check the version after loading the locked row and again inside the aggregate method. DELETE uses a tenant-qualified row lock and version check in a transaction; it requires no field-schema write validation. EF predicates independently protect detached and stale writes/deletes. Foreign keys continue to protect contacts, activities and Sales references.

## Reliability

Use existing SaveChanges transactional audit/source Outbox. Rejected validations, stale API/EF writes, failed reference deletes and transaction rollbacks leave no phantom evidence/events. Version-only edits are recorded. Do not retry stale business commands or publish after commit; the existing durable relay is unchanged.

## Acceptance and verification

| ID | Observable result | Verification |
| --- | --- | --- |
| AC-01 | New and migrated customers start at 1; create/read/list/update expose versions; valid edits increment once | Domain, API and populated migration tests |
| AC-02 | Missing/invalid versions return 400; stale edits/deletes return 409; no state/version/timestamp/audit/event changes | Signed-JWT API and direct Wolverine tests |
| AC-03 | Concurrent edits, and update/delete races using one observed version, cannot both succeed | Real PostgreSQL concurrent HTTP and independent EF contexts |
| AC-04 | Foreign IDs remain invisible; detached update/delete spoofing cannot cross tenants, even with the right version | API and SQL-predicate isolation tests |
| AC-05 | Protected/archived/historical Custom Fields survive updates and stale callers cannot restore old values; schema/row lock behavior remains | Custom Fields and deterministic lock regression tests |
| AC-06 | Current grants, cross-module references, successful delete evidence and rollback behavior remain intact | Existing and new integration tests |
| AC-07 | Release build/tests, seven EF model checks and reviewed migration pass; English docs/examples and roadmap match | Build/test/EF/Markdown checks and verified local smoke |
| AC-08 | Basic edits preserve visible and hidden values across grant changes, reject custom values and leave stale rows and evidence unchanged | CustomerConcurrencyTests and generated OpenAPI |

## Migration, configuration and compatibility

Generate a new Customers migration (do not edit historical migrations): add Version bigint NOT NULL DEFAULT 1 with a positive check. Preserve all IDs, timestamps, JSONB data, indexes, composite keys and external foreign keys. Backfill is not a business edit and creates no audit/events. Down removes only the added version column/check; it discards concurrency history and is not an application-data rollback strategy.

Apply migrations explicitly, in the existing module order. Inspect the target before applying only to the local Compose development database; no shared/production migration is authorized. No new configuration is needed. Update consumers to send expectedVersion before deploying the new API.

## Delivery results

- Implemented the flat update DTO, required version validators for inline Wolverine/HTTP, versioned aggregate operations and tenant-qualified transactional DELETE. All create/get/list/update responses expose the version, and entity metadata marks it as a read-only Integer. Existing create and cross-module lookup contracts are unchanged.
- [Domain tests](../tests/OpenNexusApi.Tests/Unit/CustomerVersionTests.cs) and [PostgreSQL/API tests](../tests/OpenNexusApi.Tests/Integration/CustomerConcurrencyTests.cs) cover all acceptance criteria, including identical/field-only edits, concurrent edits, update/delete races, independent EF conflicts, malformed versions, exact persisted timestamps, schema/row lock waits, direct authorization/validation and referenced-delete rollback. Existing detached tenant-spoofing and archived/protected-field tests passed with explicit versions.
- Focused Customers/Custom Fields suite: **67 passed** before the additional reference-rollback case. Final `dotnet test OpenNexusApi.slnx -c Release`: **279 passed, 0 failed, 0 skipped** (31 new cases over DIR-02). `dotnet build OpenNexusApi.slnx -c Release --no-restore`: **0 warnings, 0 errors**.
- All seven `dotnet ef migrations has-pending-model-changes` checks passed. Reviewed migration `20261209060252_CustomerOptimisticConcurrency`: one required bigint Version column defaulting to 1 plus a positive check, inside a transaction. The populated migration test verifies retained IDs, tenant, JSONB (including a nested legacy version key), timestamps and the positive check.
- Applied only to verified local Compose PostgreSQL at `127.0.0.1:5433`, database `opennexus`. Local Customer/Tenant/Contact counts remained zero; automated tests used disposable Testcontainers PostgreSQL/RabbitMQ. Confirmed all five incoming Customer foreign keys from Contacts, Activities and Sales remain present. PostgreSQL, Redis and RabbitMQ are healthy locally.
- Local Release API smoke: liveness/readiness and OpenAPI returned 200, anonymous Customers returned 401. OpenAPI includes response/PUT/DELETE versions and mutation 409 responses. The temporary smoke process was stopped and its port released.
- Updated English README files, HTTP examples, agent conventions and roadmap. Original audit/reliable-events MVP gaps DIR-02/CUST-01 are closed. Opportunity/contact links (SAL-02) remain planned.
