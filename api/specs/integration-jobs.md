# INT-03: Durable integration jobs

Status: proposed; implementation not started

Owner: Integrations module

## Goal and scope

Give trusted OpenNexus code a way to enqueue bounded, recoverable integration work that survives a process restart. The first implementation should support one code-registered job kind and a test-only handler that demonstrates an idempotent PostgreSQL effect. Do not expose a generic HTTP enqueue endpoint, configurable scripts, arbitrary destinations, a scheduler UI, or an external integration in the first slice. Keep existing Outbox and webhook behavior unchanged.

## Contracts and lifecycle

- Producers call a typed, in-process enqueue contract for a registered, versioned job kind. Persistence records a generated job ID, the trusted tenant, kind/version, a bounded typed payload or reference, idempotency key and availability time. Never infer tenant or actor from a job payload or broker headers. Resolve tenant through the already-authorized caller or a canonical persisted source record.
- Within a tenant and kind, an identical enqueue with the same idempotency key returns the existing ID. A different payload under the same key is a conflict. Enqueue can be atomic with writes in the owning transaction; a cross-module producer must instead use a canonical Outbox event and an idempotent subscriber. Do not imply atomicity across unrelated DbContexts.
- Initial states: Pending → Running → Succeeded; a retryable failure or abandoned lease returns the job to Pending with backoff; retry exhaustion or permanent failure produces Failed. Cancelling a Pending job moves it to Cancelled. For Running jobs persist the cancellation request, signal the handler cooperatively and linearize cancellation against effect completion. A committed effect wins over a later cancellation; do not report Cancelled as a rollback of an already committed effect.
- Workers claim one due job in a short PostgreSQL transaction and execute outside that transaction. Each claim increments attempts and receives a fresh lease token with an expiry. Completion, retry and lease renewal require the current token and tenant. An expired worker may not commit a local effect or finalize a job after another worker has claimed it.
- Use bounded retries, lease duration and a per-attempt timeout. Link the cancellation token to host shutdown and persisted cancellation. Shutdown leaves incomplete work for lease recovery instead of marking it as a business failure. Persist sanitized reason codes rather than exception content or job payloads in logs.

## Data, tenant scope and transactions

- Store job state under the Integrations schema. Enforce uniqueness on tenant/kind/idempotency key, index due work and expired leases, and use tenant-inclusive keys for lookups and any relationships. Only infrastructure may perform a bounded unscoped due-job scan selecting routing metadata; claim, handler work and finalization must use an immutable, verified tenant scope.
- For the initial PostgreSQL handler, verify the live lease and cancellation state under lock and commit its effect, a receipt uniquely keyed by tenant/job ID, and Succeeded state in one transaction. Duplicate attempts must not apply the effect twice. Never hold a database lock across remote I/O. Any later external effect must define a separate idempotency contract before registration; the runtime offers at-least-once execution, not exactly-once calls.
- A user-initiated producer must authorize through the existing typed Wolverine request pipeline before enqueue, and the worker must revalidate current access before running work on a user's behalf. Background infrastructure is not an implicit Owner; do not run user commands by bypassing their policy. The MVP should expose no tenant-level arbitrary job ingress or public job listing.

## Acceptance and verification

| ID | Observable result | Verification |
| --- | --- | --- |
| AC-01 | A committed job survives a restart and processes no earlier than its availability time; a rolled-back enqueue leaves no runnable job. | PostgreSQL integration test with separate worker scopes and controlled time. |
| AC-02 | Identical concurrent enqueues return one job ID; a conflicting payload does not replace it; another tenant may use the same key independently. | PostgreSQL uniqueness and isolation test. |
| AC-03 | Concurrent claims and an expired worker do not double-apply the local effect or write with a stale lease. | Two-worker PostgreSQL test with a forced crash window and durable receipt assertion. |
| AC-04 | Timeouts and transient failures retry with bounded backoff; exhaustion or a permanent failure retains a sanitized terminal record. | Deterministic clock and failing-handler integration tests. |
| AC-05 | Pending cancellation prevents execution; running cancellation wins before the effect commit or reports that completion already won. | Cancellation tests covering both transaction orderings and worker shutdown. |
| AC-06 | Tenant B cannot inspect, claim, cancel or complete tenant A's job through tenant-scoped entry points; revoked callers' jobs do not produce effects. | Authorization and isolation tests including direct service calls without HTTP. |
| AC-07 | Existing audit, Outbox and webhooks still behave as before; no payload or credentials appear in logs. | Existing Release suite, targeted log test and EF model verification. |

## Migration and verification status

An eventual additive migration must be generated and tested against local PostgreSQL only. No configuration change, migration, worker or runtime behavior is included in this specification. Resume by implementing the tenant-scoped job model and enqueue/claim contract with tests for AC-01 and AC-02; effect execution and cancellation follow in separate changes.
