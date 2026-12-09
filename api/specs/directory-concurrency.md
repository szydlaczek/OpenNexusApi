# Directory optimistic concurrency (DIR-02)

Status: completed (2026-12-08). Owner: Directory bounded context.

Follow-up: [CUST-01](customer-concurrency.md) now implements Customers optimistic versions. The Directory delivery results below record the scope as of 2026-12-08.

## Scope and API compatibility

Add Version to Tenant, UserProfile, Role and Membership roots, initially 1. Mutations check the client's expected version in Domain and use an EF concurrency token for atomic SQL enforcement. Tenant locks, last-Owner rules, issuer/subject ownership, current Directory grants and transactional audit/Outbox remain active. Customers concurrency is CUST-01 and is outside this task.

This is an intentional request-contract change: preserve existing flat JSON properties and require an additional expectedVersion field. Missing/null/invalid versions return 400, stale versions return 409. No compatibility fallback silently selects the current version. Responses and lists expose each root's version. Role/membership versions cover their own fields/role IDs; changing a role's grants or a user's profile does not silently increment every referencing membership.

- PUT `/api/tenants/{id}`: `{name,isActive,expectedVersion}` with a positive version. Successful writes increment once. The existing permission/provisioning rules apply; an ordinary Owner cannot restore a disabled tenant, including an in-flight request authorized before disablement.
- PUT `/api/me`: `{displayName,email?,expectedVersion}`. GET `/api/me` exposes profile.version=0 and profile.id=null if no persisted profile exists. Explicit expectedVersion=0 creates a profile at version 1; a positive version updates only an existing exact issuer/subject profile. Creating over an existing identity, updating a missing profile or racing another first creation returns 409. Invalid input/stale saves create no phantom profile/audit/event. Provisioning and membership creation may still initialize a missing profile at version 1 without a separate profile edit.
- POST `/api/roles` retains `{name,permissions}`. PUT `/api/roles/{id}` uses a separate DTO with the same fields plus positive expectedVersion. DELETE `/api/roles/{id}?expectedVersion=...` also requires the current version. System Owner/assigned-role and anti-escalation rules remain enforced.
- PUT `/api/memberships/{id}`: `{isActive,roleIds,expectedVersion}` with a positive version. Role-only changes increment the membership version and explicitly track new child assignments as Added. Stale edits cannot re-enable revoked access or undo role assignments. There are no new tenant/profile/membership delete endpoints.

Configured provisioning administrators may GET `/api/tenants/{id}` for the target tenant, including disabled tenants and without membership, to obtain its current version for restoration. Other callers retain self-membership/active-tenant visibility. This narrow global Directory read grants no access to business records, memberships or roles. Tenant lists remain scoped to the caller's active memberships.

## Domain, persistence and transactions

Expected versions are mandatory arguments to aggregate mutation/delete checks; no unversioned mutation overload remains. Validate before mutating and increment only after successful validation. Preserve finer-grained domain access checks before disclosing version conflicts where applicable.

Map four Version columns as required positive bigint concurrency tokens, with migration default 1 for existing records. Global profile issuer/subject also participate in update predicates, protecting exact identity on detached writes. Keep TenantId concurrency predicates on tenant-owned roots. MembershipRole remains a child whose changes are guarded by the membership version, not an independently versioned public resource.

Explicit Directory transactions/tenant locks remain. Profile SaveChanges relies on EF's atomic save transaction plus Version/identity predicates and the existing unique issuer/subject index. A concurrent first-profile or bootstrap insert may lose the unique-index race with 409; no retry overwrites the winning profile. Never retry a stale application write automatically.

Audit and source events are inserted in the business save transaction. Version-only and role-only edits produce proper evidence; rejected mutations, concurrency failures and delete conflicts leave no extra audit/events. Generating/applying migrations does not backfill historical audit events.

## Acceptance and verification

1. Existing and newly created roots have version 1; reads/lists return versions. Successful edits increment once and stale edit/delete requests return 409 without overwriting the first writer.
2. Missing/null/negative versions are rejected through FluentValidation, also for direct Wolverine calls; zero is allowed only for first profile creation. Authorization precedes validation.
3. Profile first-create/update/races, issuer isolation, detached identity spoofing and no-tenant identity access are covered independently of selected tenant.
4. Signed-JWT APIs preserve revocation, tenant isolation, finer role grants, system Owner/last Owner, provisioning/restoration and concurrent membership changes. Provisioner target reads expose only tenant details/version.
5. Real PostgreSQL tests cover EF stale saves/deletes, role-only membership edits, transaction rollback and audit/source event atomicity. Existing tests are adapted to supply the version they actually observed.
6. Release build/tests and EF model checks pass; review SQL/backfill and apply only to a verified local development database. Update English README/HTTP examples, relevant instructions and ROADMAP. Commit only the complete verified result.

## Delivered verification

- [Domain version tests](../tests/OpenNexusApi.Tests/Unit/DirectoryVersionTests.cs) verify initial/incremented versions and unchanged aggregate state/version after stale, invalid or forbidden changes.
- [Directory concurrency tests](../tests/OpenNexusApi.Tests/Integration/DirectoryConcurrencyTests.cs) cover all four root types over signed-JWT HTTP, concurrent requests, independent EF stale saves/deletes, migration of pre-existing rows, global-profile identity predicates, first-profile races, role-only membership changes, provisioner visibility and direct Wolverine validation/authorization. Malformed or overflowing DELETE version parameters return a generic 400 without binding details.
- Existing Directory, audit, cross-tenant, immediate-revocation, escalation, Owner and in-flight-disable tests passed with explicit versions. The Release suite passed **248 tests, 0 failed, 0 skipped**, including **37 new cases**. Release solution build passed with **0 warnings and 0 errors**.
- All seven `dotnet ef migrations has-pending-model-changes` checks passed. Reviewed migration `20261208202506_DirectoryOptimisticConcurrency`: four required bigint columns defaulting to 1 and four positive-version checks, in a transaction; existing business data is retained. The isolated PostgreSQL backfill test starts at the preceding migration and verifies all four root types at version 1.
- Applied the migration to the verified local Compose PostgreSQL at `127.0.0.1:5433`, database `opennexus`. Local Directory and Customers row counts remained zero; automated tests used isolated Testcontainers databases. No shared or remote database was migrated.
- Local Release API smoke: `/health/live`, `/health/ready` and `/openapi/v1.json` returned 200; anonymous `/api/me` returned 401. OpenAPI exposes the four response versions, four expectedVersion inputs and role DELETE query parameter. The temporary smoke process was stopped.
- English README/HTTP examples, Directory contract notes, backend agent instructions and the shared roadmap were updated. Customers versions remain planned as CUST-01; this task does not implement that separate scope.
