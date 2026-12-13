# Audit and reliable events

## Scope and guarantees

Platform infrastructure records every entity creation, update and deletion made through the five module DbContexts. An append-only audit entry and an immutable source event are inserted in the same PostgreSQL transaction as the business change. Rollback removes all three. No HTTP request publishes to a broker after committing business data.

Audit contains UTC time, event ID, entity type/ID, operation, changed property names, verified issuer/subject (or an explicit system actor), and correlation ID. It deliberately contains no field values, JSON contents, tokens, emails or role grants. Tenant entities use their persisted tenant ID. Directory Tenant uses its own ID; global UserProfile has no tenant and is visible only in its actor's personal audit. Operational delivery state is separate from immutable evidence.

A source Outbox relay uses PostgreSQL row locks and SKIP LOCKED to support concurrent workers. It hands a stable event ID to Wolverine's PostgreSQL durable outbox, then marks the source queued. Wolverine sends to a durable RabbitMQ queue and receives through its durable PostgreSQL inbox. A crash between handoff and source commit can repeat delivery: the consumer deduplicates by source event ID using a unique receipt. Delivery is at least once, never a promise of exactly-once external side effects. The initial consumer records receipt; integrations must implement their own transactional/idempotent effects.

Relay failures use bounded exponential backoff and eventually retain a failed record. Rabbit transport outages are recovered by Wolverine's durable outbox. Consumer failures have delayed retries followed by Wolverine error storage. Operators can replay an unreceived source event using its original ID, after fixing the cause. Failed delivery never erases audit evidence.

## API and access

- `GET /api/audit` and `GET /api/audit/{id}` require `audit.read`; current tenant only, paginated (1-100), with entity type/ID, operation and UTC date filters.
- `GET /api/audit/me` requires authenticated external identity and returns only global entries attributed to that exact issuer/subject.
- `GET /api/events` and `GET /api/events/{id}` require `events.read`; current tenant only, paginated, with Pending/Queued/Received/Failed status.
- `POST /api/events/{id}/retry` requires `events.retry`, requeues a queued/failed unreceived event and records an audit entry. Unknown/foreign events return 404; pending/received events return 409. No payload/type/tenant override is accepted.

All HTTP queries and commands run through the existing authorization/FluentValidation Wolverine middleware. The internal receipt notification is the only explicit infrastructure exception; it resolves canonical data by event ID from the trusted database and never runs application commands or accepts a tenant from message headers.

## Persistence and operations

Shared `audit` and `messaging` tables are owned by OperationsDbContext in Platform.Persistence; module mappings exclude them from module migrations. Apply Operations migrations before module migrations. Module contexts must call the base OnModelCreating and preserve the SaveChanges interception. Global directory attribution is explicitly configured by its owner, without Platform importing module types.

Wolverine storage uses its own `wolverine` schema. Development can provision that storage and the Rabbit topology automatically; production uses explicit JasperFx resource setup before startup. Business/operations EF migrations are never run automatically by the API. RabbitMQ and PostgreSQL are required for background delivery; Redis remains provisioned but unused by this feature.

## Acceptance and verification

1. Successful CRUD across modules records metadata and source events; forced FK/concurrency failures and explicit rollback leave no phantom evidence/events.
2. Audit identifies HTTP actors, provisioning tenant creation and global profile edits correctly. Neither responses nor persistence copy protected values.
3. Missing identity/grants are denied; tenant read/list/replay isolation and global personal audit isolation hold.
4. Broker/relay failure retains committed data and pending events. Retry/backoff exhaustion and authorized replay are observable.
5. Duplicate/concurrent deliveries create one receipt; relay concurrency does not lose events. A fresh worker can recover persisted pending work without HttpContext.
6. Existing API/domain/architecture tests pass; all EF model snapshots match. Documentation and English skills describe the actual behavior and limitations.

## Implementation and verification results

- Replaced the synchronous in-process CustomerCreated publication with transactional metadata notifications across Customers, Directory, Metadata, Contacts and Activities. Existing explicit business/schema/Owner transactions are preserved; automatic EF transaction middleware is not enabled.
- Added Operations migrations, five snapshot-only module migrations, append-only PostgreSQL audit protection, permission-controlled audit/delivery APIs and audited source replay. Global profile and provisioning/restoration attribution is covered independently of the selected tenant.
- Added real RabbitMQ routing, PostgreSQL durable Wolverine outbox/inbox, delayed receiver retries and native PostgreSQL error storage. The initial consumer records an idempotent receipt; further business integrations require separate subscriber receipts and effects.
- Debug and Release suites: **169 passed, 0 failed, 0 skipped**. Coverage includes atomic rollback/FK/concurrency failure, field-value exclusion, grants and tenant isolation, concurrent relays/duplicate receipts, handoff backoff/exhaustion/replay, RabbitMQ stop/start recovery, and a poisoned notification retained after native retries.
- Release solution build: zero warnings/errors. All six EF model-consistency checks passed. All 15 English project skills passed the official validator; local links/code fences passed across 29 Markdown documents.
- Applied only the verified local Compose database migrations at `127.0.0.1:5433`, then ran explicit `resources setup`. Existing customer row count was unchanged (0 before/after). Local API smoke check: live/ready 200, unauthenticated audit/events 401, six new OpenAPI paths; RabbitMQ reports a durable `opennexus.changes.v1` queue. The smoke-test API was stopped; local dependencies remain available for Visual Studio.

## Framework references

- [Wolverine PostgreSQL durability](https://wolverinefx.net/guide/durability/postgresql)
- [RabbitMQ transport](https://wolverinefx.net/guide/messaging/transports/rabbitmq/)
- [Failure policies](https://wolverinefx.net/guide/handlers/error-handling)
- [Message storage management](https://wolverinefx.net/guide/durability/managing)

## INT-02 subscriber extension

The sealed RecordedChange receiver now resolves canonical source metadata and awaits scoped IRecordedChangeSubscriber effects before its operational receipt. Integrations owns a separate atomic fanout receipt/delivery transaction, so repeats after a partial subscriber failure remain idempotent. Source Received confirms local acceptance; webhook HTTP success/retries have separate delivery state. No additional application message bypass or after-commit publishing was introduced. See [webhooks](webhooks.md).
