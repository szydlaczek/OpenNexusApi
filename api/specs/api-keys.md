# Tenant API keys (INT-01)

Status: completed (2026-12-09).
Owner: Directory credentials and grant management; Platform.Security authentication.

## Goal and scope

Allow machine integrations to use tenant-scoped API keys without weakening external JWT validation, human administration, current Directory access, Custom Fields or atomic audit/source events. An API key is a stable service identity across secret rotations, not a human UserProfile or Owner membership.

Keys are sponsored by the issuing human's tenant membership. Effective permissions are the intersection of explicitly configured key grants, the sponsor's current grants and permissions explicitly marked API-key eligible in the catalog. Sponsor removal/disablement, role grant removal, tenant disablement, expiry, rotation and revocation take effect on the next request. Already authorized in-flight business work retains the existing request-snapshot semantics.

No independent service-account/role CRUD, sponsor transfers, background jobs, webhooks, usage analytics or Redis permission cache is introduced.

## Credentials and trusted identity

Accept only Authorization: ApiKey onx_<32-hex-key-id>.<43-character-base64url-secret>. Generate 32 cryptographically random secret bytes. The public ID is a selector; the complete 80-character credential is hashed with SHA-256 and verified with constant-time comparison. Store only its digest; return plaintext only once after successful create/rotation with no-store. Never return hashes in DTOs or put credential values in audit/events/logs/query strings. Production callers use HTTPS.

An ASP.NET authentication policy scheme selects the existing Bearer handler or the new ApiKey handler from Authorization. It never falls back from an invalid API key to JWT; mixed/duplicate credentials are rejected. JWT issuer/audience/signature configuration remains unchanged. The verified database credential supplies tenant, key ID and credential generation; headers/payloads cannot override tenant.

The trusted machine principal has its own authentication type and reserved issuer urn:opennexus:api-key, subject=key ID, and no role/permission claims. JWT claims cannot select machine access logic. Audit attributes business writes to this service issuer/subject. API keys cannot use human identity endpoints (/api/me, tenant enumeration/provisioning, personal audit), key administration or other catalog permissions not explicitly eligible.

## HTTP and application contracts

Human active members require directory.api-keys.read for GET /api/api-keys (paged) and /{id}; directory.api-keys.manage for POST, PUT /{id}, POST /{id}/rotate and POST /{id}/revoke. These are explicitly human-only Wolverine requests as well as HTTP-protected operations.

- Eligible grants: GET /api/api-keys/permissions requires the same human-only read grant and returns the intersection of eligible catalog permissions and the caller's current grants.
- Create: {name,permissions,expiresAt}; returns 201 {key:<safe metadata>,credential:<one-time secret>}.
- Update: {name,permissions,expectedVersion}; returns metadata. Expiry is unchanged.
- Rotate: {expiresAt,expectedVersion}; returns 200 with a one-time credential, preserving key ID/sponsor/configured grants and immediately invalidating the old secret. Expired non-revoked keys may be renewed by rotation; revoked keys cannot be restored.
- Revoke: {expectedVersion}; returns metadata with revokedAt set. Revocation is terminal; no delete endpoint or automatic retry.
- Metadata contains ID, name, configured permissions, expiry/revocation, aggregate version, credential generation, sponsor membership ID and creation/update timestamps. No digest/secret on reads. Configured grants are a ceiling, not a promise of currently effective sponsor grants.
- Initial aggregate/credential versions are 1. Update/revoke increment aggregate version; rotation increments both. Stale versions return 409, missing/invalid versions/input 400, foreign/unknown IDs 404. Invalid/revoked/expired/sponsor-disabled credentials return generic 401; authenticated keys lacking an effective operation grant return 403.

Creation and all credential mutations hold the existing tenant transaction lock, then reload human membership/grants uncached so in-flight demotion cannot mint or rotate using stale access. Actors must hold manage and every current/requested configured business grant. Sponsor is assigned from the exact authenticated human issuer/subject and cannot be supplied or changed by payload. Future administrative permissions are API-key ineligible by default; Customers, Contacts, Activities, Sales and Custom Field administration deliberately opt in.

## Domain, persistence and reliability

Directory owns an ApiKey aggregate with private setters/factory/methods, required tenant/sponsor IDs, copied bounded distinct grants, name, digest, mandatory UTC expiry (future, at most 365 days), terminal revocation, Version and CredentialVersion. Domain validates supplied authorization/catalog/time facts before mutation; cryptographic generation stays outside Domain.

Add directory.api_keys with tenant filter, TenantId/Version concurrency predicates, positive version constraints and a composite (TenantId,SponsorMembershipId) FK to Directory membership with restricted deletion. Preserve Directory's existing global roots, tenant locks and last-Owner rules. The only pre-authentication global key lookup is by random credential ID to verify the digest; access resolution uses explicit verified tenant/sponsor predicates while HttpContext.User is still being established.

Use existing TenantDbContext atomic metadata audit/source events. Credential generation is not persisted or returned before a successful business save/commit. Failed/stale/escalating operations create no partial credentials/audit/events. Authentication itself is read-only. New expiry and access checks use an injectable BCL TimeProvider, without changing JWT lifetime validation.

## Acceptance and verification

| ID | Observable result | Verification |
| --- | --- | --- |
| AC-01 | A human admin creates/scopes/reads/updates/rotates/revokes a key; secrets appear only on successful issuance and are hashed at rest | Domain, API, database/audit/log tests |
| AC-02 | Key business access is tenant-bound, never Owner, and constrained by key/sponsor/eligible grants including metadata and protected fields | Signed-JWT plus real key API/direct-Wolverine tests |
| AC-03 | Revocation, expiry, rotation, sponsor/role/tenant disablement block the same credential on the next request | API tests with controlled time/current database grants |
| AC-04 | Malformed/mixed/forged credentials and machine admin/identity attempts cannot bypass JWT, tenant or human boundaries | Authentication/security regression |
| AC-05 | Version races, detached writes, composite FKs and in-flight demotion preserve isolation and atomic evidence | PostgreSQL concurrency/rollback tests |
| AC-06 | Additive migration preserves existing roots; Release suite/build, seven EF checks and documentation/skills pass | Migration, tests, EF, smoke, Markdown/skill validation |

## Migration and deployment

Generate a new Directory migration; no other context/schema or external dependency is needed. Inspect SQL, apply only to verified local Compose PostgreSQL, and keep the existing module migration order. Existing JWT clients are unaffected. No seeded key, default service Owner, plaintext configuration secret or production migration is authorized. Configure real integrations using their own secret storage; examples use placeholders.

Design references: [Microsoft policy schemes](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/policyschemes?view=aspnetcore-10.0) for explicit authentication forwarding, and [OWASP REST security](https://cheatsheetseries.owasp.org/cheatsheets/REST_Security_Cheat_Sheet.html) for HTTPS and keeping API credentials out of URLs. Runtime correctness is verified against the installed .NET build and local security tests.

## Delivery results

- Release build: zero warnings/errors. Full Release suite: **417 passed, 0 failed, 0 skipped** (40 new cases over META-02).
- [Domain/catalog/credential tests](../tests/OpenNexusApi.Tests/Unit/ApiKeyDomainTests.cs), [API lifecycle tests](../tests/OpenNexusApi.Tests/Integration/ApiKeyTests.cs), [security/persistence/race tests](../tests/OpenNexusApi.Tests/Integration/ApiKeySecurityTests.cs) and [field/Owner/log tests](../tests/OpenNexusApi.Tests/Integration/ApiKeyVisibilityTests.cs) cover the acceptance criteria. Existing signed-JWT, architecture, metadata, Sales and reliable-delivery regressions also pass.
- Seven EF model checks passed. Migration `20261209210615_TenantApiKeys` creates only the new Directory table/indexes/constraints; reviewed SQL and applied only to the inspected local Compose PostgreSQL. A populated disposable database migration/rollback test preserves existing tenant/user/membership data and versions/timestamps.
- Local liveness/readiness/OpenAPI returned 200; anonymous key/business requests returned 401. OpenAPI exposes safe metadata and explicit one-time issuance DTOs, with no digest schema. The temporary smoke API was stopped; PostgreSQL, Redis and RabbitMQ remain healthy.
- All 16 project skills validated; English README/HTTP examples/conventions and four existing skills updated. No seeded key, production migration, webhook/job/search/cache implementation or secret committed.
