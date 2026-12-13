# Outbound webhooks (INT-02)

Status: completed (2026-12-13).
Owner: Integrations bounded context; Platform owns canonical event delivery and Directory owns current membership access.

## Goal and scope

Deliver authenticated tenant change notifications to external HTTPS subscribers. Reuse the existing atomic source Outbox, durable Wolverine/RabbitMQ receiver and canonical source IDs. Add a separate Integrations module with pure Domain, subscription administration and durable deliveries/attempts. Development verification uses controlled test transports and does not contact a live provider account.

Notifications cover the six registered business entities (Customers, Contacts, Activities and Sales opportunities/quotes/orders), and Created/Updated/Deleted operations. Payload v1 includes only schemaVersion, eventId, tenantId, entityType, entityId, operation and occurredAt. It excludes field values/names, actor identity, correlation data, credentials and Directory/Metadata/Integrations administration. Receivers fetch business data separately through their scoped API credentials. No backfill of pre-subscription events, arbitrary payloads, inbound webhooks, general job engine, search or Redis cache.

## Administration and access

All requests use human-only Wolverine requests, authorization before FluentValidation and existing JWT validation/current database access. New permissions are API-key ineligible: integrations.webhooks.read and integrations.webhooks.manage. Owner receives both automatically; other roles need explicit grants.

- GET /api/webhooks (paged 1–100), /{id}: safe subscription metadata.
- GET /api/webhooks/event-types: entity/operation catalog intersected with the human caller's current entity read grants.
- POST /api/webhooks: {name,url,entityTypes}, returns 201 {subscription,secret}; sponsor issuer/subject assigned from the authenticated human, never input.
- PUT /api/webhooks/{id}: {name,url,entityTypes,isActive,expectedVersion}, returns safe metadata. Sponsor is immutable. No delete/sponsor transfer; disable instead.
- POST /api/webhooks/{id}/rotate: {expectedVersion}, returns {subscription,secret}; next attempt uses the new secret, no old-secret overlap.
- GET /api/webhooks/deliveries and /deliveries/{id}: paged delivery metadata and safe attempt history; optional subscriptionId/status filters.
- POST /api/webhooks/deliveries/{id}/retry: {expectedVersion}; only Failed/Suspended, same delivery/event IDs and payload, new bounded cycle; returns metadata. No payload/tenant/destination override.

Human manage operations require current manage plus every old/requested entity read grant. Read operations require webhook read; replay additionally requires current subscription sponsor access and current entity read grants. Metadata includes versions, selected entities, active state and sponsor, but never protected signing material. Responses use no-store. Versions start at 1; stale writes/replay 409, invalid/missing versions 400, foreign/unknown IDs 404. Same scoped request snapshot rules as business JWT operations; dispatch independently reloads current sponsor grants and tenant state. Disabled/inaccessible/currently filtered subscriptions suspend pending delivery without HTTP; re-enable/regrant and authorized replay resumes it.

## Secrets, signatures and destination safety

Generate a distinct 256-bit signing secret per subscription, shown only at creation/rotation as whsec_<base64url>. Unlike inbound API keys, the sender must recover this key: persist only ASP.NET Data Protection ciphertext bound to tenant and subscription ID. Keep the key ring durable/shared across replicas and encrypted through deployment configuration. Expose optional Webhooks:KeyRingPath; default Development storage is within ignored .local. Outside Development require an explicit persistent path. Losing keys fails delivery closed; rotate and replay after repair. No secret/ciphertext values in DTO reads, audit/event values, exception/log output or repository examples.

POST UTF-8 application/json with X-OpenNexus-Event-Id, X-OpenNexus-Delivery-Id, Idempotency-Key (= stable delivery ID), X-OpenNexus-Timestamp (Unix seconds), X-OpenNexus-Signature (v1=<lowercase HMAC-SHA256 hex>). Signing bytes are UTF8(timestamp + "." + exact body); HMAC key is UTF8(full whsec_ credential). Receivers use constant-time comparison, a bounded timestamp tolerance (e.g. five minutes), and durable delivery-ID deduplication. Fresh timestamps/signatures on retries do not change payload/event/delivery IDs.

Accept absolute HTTPS URLs on port 443 only, at most 2048 characters, no userinfo/query/fragment, DNS hostname required (no IP literals or localhost names). A connection-time DNS resolver rejects any non-public/special address (IPv4/IPv6 including mapped/private/link-local/multicast/documentation/transition ranges). Connect only to validated numeric addresses through SocketsHttpHandler.ConnectCallback, preserving hostname/SNI and normal TLS verification. Disable redirects, proxies, cookies and automatic credentials; use HTTP/1.1 and close each connection so every attempt revalidates DNS. Timeout is ten seconds including DNS/connect/headers; ignore response bodies and headers, do not log URL paths. No arbitrary headers or local/private destination bypass in production configuration. Tests substitute controlled resolver/connector/transport seams.

## Domain and persistence

WebhookSubscription is a tenant aggregate with immutable sponsor identity, protected secret, secret version, UTC creation boundary, selected copied entity types, active state and optimistic version. Domain enforces distinct registered selections, HTTPS shape and versions before mutation. Crypto, current authorization and persistence remain outside Domain.

WebhookDelivery is a tenant aggregate with subscription/source event IDs, immutable metadata payload, Pending/Succeeded/Failed/Suspended states, total and cycle attempts, next due time, safe outcome code and version. Attempts are tenant-owned immutable child records with attempt number, UTC time, optional HTTP status and error code. Retryable: transport/timeouts, HTTP 408/425/429 and 5xx; all 2xx succeed, redirects/other statuses fail terminally. At most five HTTP attempts per cycle with bounded exponential delay; explicit replay resets the cycle, preserves prior attempts and stable idempotency IDs. Ordering across events is not guaranteed.

IntegrationsDbContext extends TenantDbContext. Tenant/version predicates, composite subscription/delivery/attempt FKs and unique (TenantId,SubscriptionId,EventId) prevent cross-tenant references and duplicate fanout. New schema integrations; restricted tenant/source FKs are explicit in migrations. The Integrations migration owns a supporting unique audit.entries (TenantId,Id) index and removes it last on rollback; foreign-source tenant references are rejected by PostgreSQL. SaveChanges preserves atomic audit/source events; webhook-generated events are ineligible, preventing a feedback loop. Infrastructure intake receipts have a unique source ID for this subscriber and commit atomically with all local fanout deliveries. Disallowed/global/pre-subscription events create no delivery. Trusted background tenant scopes are immutable, assigned from canonical source persistence, never broker headers or HTTP inputs.

## Reliability and concurrency

Extend the exact sealed RecordedChange receiver with a Platform.Core subscriber contract; resolve canonical source metadata once, await local effects, then record the existing operational receipt. Each effect owns idempotency. Integrations serializes duplicate source handling transactionally and commits its receipt/deliveries together. A failure retries via existing durable inbox policy; duplicates/crashes after local commit remain safe. No new anonymous business-message bypass or after-commit publishing.

A hosted delivery worker polls persisted due deliveries after restart. Concurrent workers use PostgreSQL row locks/SKIP LOCKED with consistent delivery-then-subscription locking; administrator updates/rotation serialize against an in-flight send. Each HTTP attempt and local result/history save form one local transaction. A crash after remote acceptance and before commit can repeat HTTP: guarantee at least once, never exactly once. Stable idempotency keys and receiver receipts handle ambiguity. Access/disable changes cannot retroactively cancel an already-running request. Errors and response bodies never enter history; operational codes only.

## Acceptance and verification

| ID | Observable outcome | Evidence |
| --- | --- | --- |
| AC-01 | Human administration/catalog/version/rotation work; machine, missing grants and foreign tenant attempts are denied before validation | API/direct Wolverine security tests |
| AC-02 | Canonical business events atomically fan out once per matching subscription; duplicates/restarts/failure rollback remain safe | PostgreSQL/Rabbit regression and subscriber tests |
| AC-03 | Current sponsor grants/tenant/active state bound dispatch; only minimal metadata leaves the API | Controlled transport and revocation tests |
| AC-04 | Receiver can verify exact signed bytes; retry/replay IDs and payload stay stable; secrets remain protected/excluded | Crypto/log/persistence/API tests |
| AC-05 | Retry limits/statuses/timeouts, suspension, concurrent workers and audited replay preserve history and one local result | Domain/worker/concurrency tests |
| AC-06 | Unsafe URL/DNS/rebinding/redirect/proxy paths cannot target internal networks | Domain/resolver/connector/HTTP policy tests |
| AC-07 | Additive migration, Release suite/build, eight EF checks and English docs/skills pass | Migration/model/smoke/document checks |

## Migration and compatibility

Add an Integrations migration after Operations, Directory and existing modules; no business tables are rewritten. Keep explicit EF migrations outside API startup. Add readiness for the eighth context. Existing JWT/API-key/business endpoints and durable native topology remain unchanged. No new container; PostgreSQL/Rabbit already provide reliability. Redis still has no application cache.

References: [OWASP SSRF prevention](https://cheatsheetseries.owasp.org/cheatsheets/Server_Side_Request_Forgery_Prevention_Cheat_Sheet.html), [SocketsHttpHandler connection callback](https://learn.microsoft.com/en-us/dotnet/api/system.net.http.socketshttphandler.connectcallback?view=net-10.0). These inform destination controls; runtime behavior is verified against the installed framework and test transport.

## Delivery results

- Full Release suite: **499 passed, 0 failed, 0 skipped** (82 new cases over INT-01); Release build: zero warnings/errors. Existing JWT/API-key, business modules, native delivery and architecture regression tests pass.
- [Domain/crypto tests](../tests/OpenNexusApi.Tests/Unit/WebhookDomainTests.cs), [network policy tests](../tests/OpenNexusApi.Tests/Unit/WebhookNetworkTests.cs), [API lifecycle/signature tests](../tests/OpenNexusApi.Tests/Integration/WebhookTests.cs), [security/FK tests](../tests/OpenNexusApi.Tests/Integration/WebhookSecurityTests.cs), [rollback/retry/native transport tests](../tests/OpenNexusApi.Tests/Integration/WebhookReliabilityTests.cs) and [migration/log tests](../tests/OpenNexusApi.Tests/Integration/WebhookVerificationTests.cs) cover AC-01 through AC-07. Controlled transport asserts exact signed bytes and verifies effects without sending to a real endpoint. Network policy tests use controlled DNS/connector seams.
- Eight EF model checks passed. Generated migration `20261212224016_InitialWebhooks` with explicit cross-context FKs and its supporting audit index; reviewed SQL, then applied only to inspected local Compose PostgreSQL. Full-row fingerprints for populated Directory, Customers and audit data survive migration/rollback/reapply in a disposable database. Generated SQL includes explicit statement terminators and was reviewed with its rollback.
- NuGet restore exposed a newly reported vulnerable transitive crypto package; centrally pin Microsoft.Bcl.Cryptography 10.0.16 in Platform.Security, retaining auditing. The installed .NET runtime includes 10.0.16; see [the advisory](https://github.com/advisories/GHSA-jhxf-6qff-p2jg). Other package versions and JWT validation are unchanged.
- Local liveness/readiness/OpenAPI returned 200 (rechecked 2026-12-13); anonymous webhook/key/business access returned 401. Seven webhook route templates expose safe metadata/one-time secret DTOs, with no protected signing material schema. No real local subscription/key was created; temporary smoke API stopped, three Compose dependencies healthy.
- All 16 project skills validated. English READMEs, HTTP examples, backend conventions, four existing skills and roadmap updated. No general jobs, inbound webhook processing, search or Redis cache added.
