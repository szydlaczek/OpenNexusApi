---
name: crm-create-subscriber
description: Add an OpenNexus durable event subscriber with atomic effects, stable idempotency keys and trusted tenant attribution. Use when implementing asynchronous event effects, not inline API commands.
---

# Durable event subscribers

Read the [conventions](../../../api/AGENTS.md), [delivery design](../../../api/specs/audit-reliable-events.md), [relay](../../../api/src/Platform/OpenNexus.Platform.Events/OutboxRelay.cs) and [receipt handler](../../../api/src/Platform/OpenNexus.Platform.Events/RecordedChangeHandler.cs). Use [crm-wolverine](../crm-wolverine/SKILL.md) for request execution.

- Module SaveChanges inserts audit metadata and a source Outbox event in the business transaction. Preserve TenantDbContext interception, IAuditActor and base.OnModelCreating; do not reintroduce post-commit publication. Audit stores property names and identifiers, never field values or JSON content.
- The relay hands a stable source event ID to Wolverine's PostgreSQL durable outbox and RabbitMQ; its receiver uses the durable inbox. Queued means accepted by Wolverine, not completed by a subscriber. Delivery is at least once, including duplicate native envelopes after a relay crash.
- The sealed RecordedChange infrastructure message is an explicit exception in ApplicationRequestPolicy. It resolves canonical source data by ID, awaits IRecordedChangeSubscriber local effects, then records an operational receipt, without running business commands. Integrations implements its own transactional fanout receipt plus durable webhook deliveries; Received never implies remote HTTP success. Do not extend that bypass to arbitrary application messages or accept tenant/access from broker headers.
- Put public business event contracts in an owner-controlled contract assembly when needed. Do not import another module's implementation or Domain. Keep identifiers, schema version and only the values the consumer actually needs; avoid personal data and secrets.
- A new effect needs its own subscriber ID and unique (subscriber ID, source event ID) receipt. Commit the receipt and local effect in one transaction. For external effects, use the source event ID as the provider idempotency key and define reconciliation for an ambiguous timeout. The existing operational receipt does not deduplicate another subscriber's work.
- Background handlers have no HttpContext or authenticated HTTP user. Resolve the canonical event tenant from trusted persistence, create an explicit immutable tenant scope and constrain every tenant-owned read/write. Never use global mutable tenant state or pretend a background event carries user permissions.
- Add deliberate Wolverine handler discovery, routing and delayed retries for the new contract. Keep business commands/queries under access middleware and avoid automatic EF transactional middleware around existing explicit transactions.
- Use IMembershipAccessReader for uncached background checks of a persisted sponsor identity and explicit trusted tenant. Do not manufacture user JWTs or use an absent HTTP tenant. Keep these reads constrained by tenant/issuer/subject and verify revocation without HttpContext.
- Source handoff retries are bounded with exponential backoff; receiver retries end in native PostgreSQL error storage. Keep errors diagnosable without exposing native payloads or exception details through tenant endpoints. Tenant replay requires events.retry, preserves the source ID and creates audit evidence.

Test atomic rollback, duplicate and concurrent receipt handling, trusted tenant isolation, broker failure/recovery, exhausted retries and replay. Verify effects rather than only invocation counts. Apply Operations migrations before module migrations; production native storage/topology setup is explicit.
