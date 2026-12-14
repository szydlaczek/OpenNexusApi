# INT-03: Durable integration jobs

Status: partial — enqueue, claim, bounded transactional probe attempts, cancellation, user access checks, AC-07 regression coverage, single-page dispatch with a durable cursor, abandoned-lease backoff and explicit renewal

Owner: Integrations module

## Goal and scope

Give trusted OpenNexus code a way to enqueue bounded, recoverable integration work that survives a process restart. The technical and user probes exercise one test-only local PostgreSQL effect. Do not expose a generic HTTP enqueue endpoint, configurable scripts, arbitrary destinations, a scheduler UI, or an external integration in the first slice. Keep existing Outbox and webhook behavior unchanged.

## Implemented boundary

Trusted Integrations code calls scoped `IntegrationJobQueue.EnqueueAsync(ProbeJob, key, availableAt)`. This technical entry point creates `probe` version 1 and rejects authenticated request contexts. Its payload is one nonempty opaque GUID, without a destination, actor or tenant. The context supplies the tenant. Keys are trimmed, case-sensitive and limited to 128 characters. A duplicate preserves the first schedule and returns the same ID. Changing the reference or version raises `job_key_conflict`.

Enqueue uses the current Integrations transaction or starts its own. Under PostgreSQL READ COMMITTED a transaction advisory lock serializes producers for a tenant, kind and normalized key before lookup. A unique index independently protects that tuple. Enqueue calls SaveChanges on the owning context, including any staged changes. Use an explicit transaction for a larger unit of work. Job changes, audit metadata and source Outbox records commit or roll back together.

`IntegrationJobClaimer.ClaimAsync` snapshots the trusted scope into a fresh context. It locks at most one due row for that tenant with SKIP LOCKED. Only due Pending jobs can receive a lease. Expired Running jobs are eligible for recovery only. A successful claim commits Running, increments attempts and issues a new one-minute lease. The token and expiry are EF concurrency predicates. Availability and expiry round up to UTC microsecond precision. Every lease counts toward the budget, including an abandoned one.

### Explicit lease renewal

Trusted infrastructure constructs `IntegrationJobLeaseRenewal` with a required tenant captured once. `TryRenewAsync(jobId, token)` returns the new UTC expiry or null. Empty identifiers, missing or foreign rows, unsupported kinds or versions, wrong tokens, non-Running states and expired leases all return null. No HTTP, heartbeat or automatic invocation is included.

The operation takes only the tenant/job row lock. It samples TimeProvider after acquiring the lock and requires a live token with **now strictly before the old expiry**. The candidate expiry is **now plus one minute**, rounded up to the next PostgreSQL microsecond when needed. Only a strict increase is saved. Equal timestamps and backward clock movement cannot stack extensions or shorten a lease. Repeated explicit calls can keep a lease alive, but each call extends the horizon only to one minute from its own sample. The 15-second attempt timer is independent and never resets.

The original expiry must still be in the future at the final clock check after saving and before commit. Otherwise renewal rolls back along with its audit and Outbox entries. Renewal never takes the effect advisory lock. Cancellation and finalization serialize on the row, and recovery skips a locked row. A committed cancellation, completion or recovery prevents later renewal. A successful renewal keeps the token, attempts and state unchanged. Stale EF updates must match the previous expiry even when the token is unchanged. No effect, receipt or access grant is issued.

[Renewal tests](../tests/OpenNexusApi.Tests/Integration/IntegrationJobRenewalTests.cs) cover tenant and token rejection, concurrent renewal, stale EF recovery, expiry while blocked in PostgreSQL, pre-commit rollback, cancellation and the independent attempt timer. Routing uses the updated expiry. The original JobLease is a snapshot. Callers must use the returned deadline. Adding LeaseUntil to the EF update predicate requires no schema change.

### Local probe completion

Trusted code calls `ProbeJobCompletion.TryCompleteAsync(jobId, token)` with a scoped tenant. It serializes duplicate executions of one lease with a transaction advisory lock and reads the tenant/job, kind, version and live lease without tracking. After the local effect it locks the row with FOR UPDATE and checks the committed state, token and time again. A missing or foreign job, wrong token, expired lease (including equality) or non-Running state returns false. Only the stored reference reaches the local effect. The sole `ILocalProbeEffect` implementation lives in tests and writes a row in a disposable PostgreSQL database. No production effect or worker is registered.

The effect, unique tenant/job receipt, terminal Succeeded state, audit and source Outbox share one transaction. Success clears both lease fields. The receipt stores only IDs and timestamps. The final clock check immediately before commit rolls back all writes if the lease elapsed during the effect or save. The effect takes the row lock only for finalization. A replacement lease invalidates stale work. Exceptions unwind the effect transaction before failure handling. A subsequent attempt after a successful commit returns false without invoking the effect. This guarantee applies only to writes inside that transaction.

### Bounded local attempts (AC-04)

`ProbeJobCompletion.RunAttemptAsync(jobId, token, stopping)` executes one attempt. The existing boolean entry point delegates to it. No code polls for work or automatically invokes another attempt.

- At most **three claims** per job. Each attempt has a **15-second** deadline starting before the advisory lock, within the existing one-minute lease. A TimeProvider timer signals cancellation linked to host shutdown. The effect must cooperate. A late return is awaited so it cannot continue using a disposed context. Deadline checks before saving and committing prevent that return from committing writes. A handler that never returns can still hold its connection and lease-specific advisory lock. Cancellation and a replacement lease do not take that lock.
- A local effect reports a known failure using `ProbeEffectException`. A transient failure or timeout releases the lease and schedules Pending **5 seconds** after the first failure or **10 seconds** after the second, rounded up to PostgreSQL microseconds. The third failure is terminal. A permanent failure is immediately terminal. A fresh claim clears the previous code.
- After rollback, a new transaction locks the same tenant/job, verifies the token and checks expiry again just before committing Pending or Failed with audit and Outbox. Missing, expired and superseded leases cannot record a failure. Host shutdown takes precedence over timeout and propagates cancellation without recording a business failure. Unexpected crashes leave the job for lease recovery.
- At or after lease expiry, the first committed recovery under the tenant claim lock clears both lease fields and records `LeaseExpired`. It preserves Attempts and returns no lease. After attempts one and two it sets Pending with AvailableAt **5 or 10 seconds** respectively after the recovery call’s single UTC TimeProvider sample, rounded up to a PostgreSQL microsecond. Even late discovery after downtime gets this delay. The third expiry produces Failed. Recovery commits audit and Outbox with the job and creates no effect or receipt.
- Routing and claim use the same inclusive expiry and availability predicates. Recovery consumes one visit. The dispatcher advances past that tenant and can continue with other firms. The recovered job disappears from eligibility until its persisted deadline, even across restarts. Repeated scans cannot extend that deadline. A later claim issues a fresh token and counts the next attempt. Cancellation and current Directory checks still apply.
- Only `Transient`, `Timeout`, `Permanent` or `LeaseExpired` can be stored as the failure code. No exception details, payloads or secrets are copied into failure metadata or logged by the runner.

### Tenant cancellation (AC-05)

Trusted code calls scoped `IntegrationJobCancellation.CancelAsync(jobId)`. The caller supplies no tenant or lease. A missing or foreign row returns null. Pending (including a scheduled retry) and Running transition directly to Cancelled under the job row lock. The transaction records `CancellationRequestedAt` in UTC, clears both lease fields and the failure code, preserves the attempt count and commits audit and Outbox. Repeating a request returns the winning terminal state without rewriting history. Cancelled is never claimable, including after a restart.

The job row determines commit order. Cancellation takes only that row lock. The effect transaction takes the tenant/job/token advisory lock first, invokes only local transactional work, then locks the job row. Under READ COMMITTED, its final read sees a cancellation that committed while the effect ran. The transaction then rolls back the effect without a receipt, success or retry. A committed success wins over later cancellation and the requester receives Succeeded. Failed also remains terminal. Local effects must leave job and receipt writes to the runner and must not take job locks.

After cancellation commits, active attempts for that tenant/job in the same process receive a cooperative token signal. The caller does not wait for the handler to exit. A different process or a missed signal relies on the durable state and final locked check. Timeout or host shutdown cannot turn Cancelled into a retry.

### Human probe access (AC-06)

`EnqueueUserProbeCommand(Reference)` is a separate in-process human-only Wolverine request. It accepts one nonempty GUID. The handler fixes the kind to `user-probe` version 1, derives the idempotency key from the reference and schedules it immediately. A replay with a different actor conflicts. The dedicated `integrations.probes.execute` permission is registered only in the test fixture. The normal catalog grants it to nobody, including Owners. There is no endpoint, production effect or new service grant.

Wolverine checks current access before validation. The handler also checks that the authenticated human's tenant matches the scoped database and reads fresh Directory access. It preserves the exact issuer and subject from the verified identity. Neither the command nor the lease supplies actor, tenant or grants. The technical kind requires both actor columns to be null. The user kind requires both to be present. Missing actor data cannot select a fallback technical path.

Each user attempt checks active membership and the fixed permission through uncached `IMembershipAccessReader` using the stored tenant, issuer and subject. It checks immediately before invoking the effect and again after saving local changes under the job lock, before commit. A denial or absent reader rolls back local work and follows the existing permanent failure path under a fresh lease check. Directory errors prevent commit. Technical probes do not impersonate a user.

A revocation visible to either check prevents a committed effect. The Directory reads and the Integrations commit do not share a lock or snapshot. A change racing the final reads can take effect after the decision. A committed effect is never undone by a later revocation. These checks cover the test probe only. Future business effects need their own operation and record authorization.

## Tenant routing for local jobs

Only Integrations infrastructure may call the internal `ReadDueJobTenantsAsync` on a dedicated context without a tenant, request user or audit actor. Each call samples UTC once. The caller requests 1–64 tenants. PostgreSQL returns at most that many distinct nonempty tenant UUIDs in ascending order after an exclusive cursor. The query matches the claim and recovery predicates for both supported probe kinds and version, including expired final attempts that require closure. It projects no job data, takes no row locks and creates no events.

Start at the empty UUID. Carry the last returned UUID across calls, even if a claim fails. Restart at the beginning after reaching the end. A single dispatcher following the cursor gives each tenant one claim opportunity per uninterrupted pass. A busy first tenant cannot occupy multiple slots or monopolize subsequent pages. Newly eligible tenants behind the cursor wait for the next pass. Pages are independent snapshots. A route grants no authority and reserves no work. Create a fresh immutable tenant scope and recheck eligibility through `ClaimAsync` before any execution. Existing user access checks still apply.

The existing B-trees on (TenantId, State, AvailableAt, Id) and (TenantId, State, LeaseUntil, Id) support the UUID range and ordering. PostgreSQL can stream ordered matches through Unique and Limit, or choose a scan and sort. The limit bounds output, not rows examined. Sparse queues and tenants with many historical rows may require substantial filtering. An isolated PostgreSQL 17 EXPLAIN ANALYZE on a simplified table with these two indexes, 100,000 synthetic rows and 5,000 tenants used the availability index, filtering out 1,134 rows to return 64 tenants. This is one example. Measure representative plans before adding a partial index or enabling polling.

[Routing tests](../tests/OpenNexusApi.Tests/Integration/IntegrationJobRoutingTests.cs) inspect the database result shape, page boundaries, duplicate work, terminal and future jobs, lease expiry at the exact boundary, scope rejection and unchanged audit and Outbox counts. They check exclusion during backoff, eligibility at the exact deadline, cancellation after discovery and exhausted-lease closure through separate scoped calls.

## Explicit single-page dispatch

Internal `IntegrationJobDispatcher.DispatchAsync(after, limit, stopping)` reads one routing page and disposes the routing context before visiting tenants sequentially. It refuses an ambient HTTP request. Each visit uses a fresh service scope and immutable tenant from the page. The existing claimer and attempt runner open separate tenant contexts. The scoped Directory reader checks the persisted identity and tenant. Only the test host supplies a local effect. No dispatcher runs automatically.

Each call tries at most one claim and one local attempt per tenant, up to the requested 1–64 tenants. It does not refill a slot after a missed claim, cancellation, exhausted lease or failed attempt. The limit bounds visits, not elapsed time. Each attempt retains the cooperative timeout. No batch transaction spans tenants.

`LastVisited` advances even on an empty claim. An empty page preserves the input cursor. `EndOfPass` means the page was short, so an exactly full final page requires one more read. Start a new pass at the empty UUID only after the end. Shutdown and unexpected exceptions propagate without returning a new cursor. Resume from the previous completed page or start over if the cursor was lost. Committed work survives, and an interrupted claim can be recovered after expiry. Repeated interruptions can delay later tenants.

### Durable page checkpoint

`IntegrationJobDispatcher.DispatchNextAsync(limit, stopping)` is the explicit durable entry point. It reads one shared checkpoint, invokes the existing bounded page with that exclusive cursor, then conditionally saves LastVisited for a full page or the empty UUID for a short or empty page. An exactly full last page needs another call to observe the end. A successful call returns the visited page. A version conflict returns null without retry. The next call always reads the database again. The lower-level stateless DispatchAsync does not change this checkpoint.

The durable entry point rejects ambient transactions and HTTP requests. Only dedicated background contexts without a tenant, request user or audit actor can read or advance the checkpoint. A plain read takes no row lock. Only the final conditional UPDATE locks the singleton until its statement commits. No checkpoint transaction or connection spans a visit. A monotonic revision changes even on reset to the same UUID. Two independent callers may visit overlapping snapshots and claim different jobs for one tenant. The one-visit limit applies per invocation. Only one completed page can publish progress from a given revision. A stale result cannot overwrite a later pass.

An exception or shutdown before publishing leaves that invocation without progress. A restart reads the last committed cursor and reroutes current work. Completed jobs keep their receipts, unfinished leases use normal expiry recovery and unvisited eligible tenants remain discoverable. A lost response during the final write can mean it committed, so reread instead of guessing. The cursor is a fairness hint, never proof of job completion. Earlier tenants becoming eligible again wait for wraparound.

[Dispatch tests](../tests/OpenNexusApi.Tests/Integration/IntegrationJobDispatchTests.cs) cover a busy tenant, cancellation between discovery and claim, grant revocation during backoff, full and short pages, HTTP rejection and rollback on shutdown. Another tenant completes in the same page that schedules recovery. Fresh dispatcher instances resume after a partially completed page interrupted by shutdown or an unexpected exception. A paused caller loses its conditional update after a second caller advances and resets the cursor.

## Target contracts and lifecycle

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

The additive Integrations migration creates `integrations.jobs` after InitialWebhooks, with a restrictive Directory tenant FK. Rolling it back drops jobs and their lease state. Stop producers and preserve needed jobs before rollback. Existing webhook tables are untouched.

Migration `20261213200055_JobCompletion` adds `integrations.job_receipts`, its unique tenant/job index and restrictive composite FK, and extends the jobs state check. Applying the constraint requires a lock and validation of existing jobs. Down restores the old constraint before dropping receipts. It fails transactionally if any job has succeeded, protecting completed work from replay. Stop writers and use a forward fix in that case. [Migration tests](../tests/OpenNexusApi.Tests/Integration/IntegrationJobMigrationTests.cs) compare populated job and subscription data across upgrade, downgrade and reapplication.

Migration `20261213205255_BoundedJobAttempts` adds nullable `Failure` and replaces the jobs check constraint under a table lock. Existing rows and attempt counts are preserved, including legacy counts over three. Stop writers before downgrade. The old constraint must validate before the column is dropped. Retrying Pending or Failed jobs block downgrade transactionally. Use a forward fix when downgrade would discard their state.

Migration `20261213210138_JobCancellation` adds nullable `CancellationRequestedAt` and validates the expanded jobs constraint under a table lock. Existing jobs keep their prior state. Stop writers before downgrade. Down restores the previous constraint before dropping the timestamp and fails transactionally if any Cancelled row exists. Use a forward fix in that case.

Migration `20261213211139_UserProbeActor` adds nullable `ActorIssuer` and `ActorSubject` plus a kind-specific check constraint. Existing jobs remain technical and receive no actor. Constraint validation locks the jobs table. Stop writers before downgrade. Down fails transactionally if any user probe exists, preserving attribution. Use a forward fix in that case.

Migration `20261214064753_AbandonedLeaseBackoff` widens only `CK_jobs_lease` to allow Pending with `LeaseExpired` after one or two attempts. Both directions replace and validate the constraint under a table lock in a transaction. No rows are rewritten. Stop old claimers before switching versions because they can replace expired leases immediately. Apply the migration before enabling new claimers. Stop writers before downgrade. Pending lease-expiry retries block downgrade transactionally. Preserve the deadline and reason and use a forward fix in that case.

Migration `20261214070754_JobDispatchCheckpoint` creates and seeds only `integrations.job_checkpoint`. Its single true primary key, exclusive tenant UUID and bigint revision are infrastructure metadata. No identity, job token, payload or key is copied. Checkpoint writes create no business audit or Outbox event. Stop and drain all dispatchers before downgrade. The downgrade locks the checkpoint table and refuses a nonempty cursor transactionally. At a pass boundary it drops only that table. EF commits each migration separately. A later refusal by an older migration can leave the checkpoint table removed. Check migration history and reapply before resuming dispatch. Reapplication starts at the empty UUID and revision zero. No old dispatcher may remain in flight across this reset. Jobs, receipts and subscriptions survive.

[Queue tests](../tests/OpenNexusApi.Tests/Integration/IntegrationJobTests.cs) cover AC-01 availability across fresh scopes, enqueue rollback and AC-02. [Probe tests](../tests/OpenNexusApi.Tests/Integration/ProbeJobCompletionTests.cs) cover AC-03 including lease replacement, concurrent completion, failure after the local write, expiry before commit and receipt isolation. [Domain tests](../tests/OpenNexusApi.Tests/Unit/IntegrationJobDomainTests.cs) cover expiry precision and terminal state. [Attempt tests](../tests/OpenNexusApi.Tests/Integration/IntegrationJobAttemptTests.cs) cover AC-04 for the local probe, including late returns, shutdown, contention and exhausted claims. [Cancellation tests](../tests/OpenNexusApi.Tests/Integration/IntegrationJobCancellationTests.cs) cover AC-05 for the local probe, including both commit orderings, missed signals and shutdown. [User probe tests](../tests/OpenNexusApi.Tests/Integration/IntegrationJobAccessTests.cs) cover AC-06 through signed Wolverine calls and direct background execution, including revocation before and during the effect.

### AC-07 evidence and limits

[Log tests](../tests/OpenNexusApi.Tests/Integration/IntegrationJobLogTests.cs) authenticate a synthetic bearer token, enqueue through Wolverine and invoke the local attempt directly against disposable PostgreSQL. They require actual EF command logs for enqueue, the execution lock and the failure update. With sensitive data logging off, the test provider inspects ordinary Debug and higher log messages, structured fields, scopes and attached exceptions for job and payload identifiers, keys, lease tokens, actor details, bearer credentials and exception markers. The cases cover revoked access, timeout and both transient and permanent failures. The tests also exercise a separate technical idempotency key. This coverage does not extend to arbitrary external sinks, database server logs or diagnostic dumps.

The job retains the data needed for execution and the restricted creation audit retains actor attribution and changed property names. Failure metadata uses only the codes listed above. [Event tests](../tests/OpenNexusApi.Tests/Integration/IntegrationJobEventTests.cs) follow a successful technical probe through three job changes and one receipt creation. Each audit record has a source Outbox row. Passing their IDs to the existing subscriber produces four Operations receipts and no webhook receipt or delivery. An eligible customer event reaches the same active subscription. No new message contract or migration is required.

### Remaining INT-03 work

- Define worker scheduling, including idle polling and handling competing callers. Recovery currently requires another explicit call.
- Cooperative cancellation signals currently stay in process. Other processes rely on the durable cancellation check.
- The effect and user permission are test-only. Any production handler needs its own authorization and any remote effect needs a separate idempotency contract. Generic job HTTP ingress remains out of scope.
