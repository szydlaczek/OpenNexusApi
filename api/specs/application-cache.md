# CACHE-01 — Application cache review

**Planned. No first Redis entry recommended.** Revisit when a source owner can demonstrate repeated expensive reads of a small, non-sensitive value shared by all authorized callers in one tenant. This review introduces no client, setting, schema change or deployment dependency.

## Current behavior

[Compose](../compose.yaml) provisions Redis 8 with append-only persistence and a loopback port. The [development settings](../src/Host/OpenNexusApi/appsettings.Development.json) include a connection string. When enabled, the [local launcher](../src/Host/OpenNexusApi/Development/LocalInfrastructureExtensions.cs) waits for PostgreSQL, Redis and RabbitMQ and can fail startup if Redis is unhealthy. The application has no registered Redis cache or Redis read path. A future runtime fallback would leave that optional development startup check unchanged.

The lowest-risk read considered was repeated module discovery during client startup. [GetModulesQuery](../src/Host/OpenNexusApi/GetModulesQuery.cs) requires active membership and projects IDs from a [singleton registry](../src/Platform/OpenNexus.Platform.Core/Modules/ModuleExtensions.cs). A Redis lookup would add a network call and serialization without removing a database query. The membership check must still run.

[Directory access](../src/Modules/Directory/Services/DirectoryAccessService.cs) reuses decisions within a [request scope](../src/Modules/Directory/DirectoryModule.cs). Never share those decisions across requests. [Metadata queries](../src/Modules/Metadata/Features/MetadataQueries.cs) filter by current access, [field schemas](../src/Modules/Metadata/Services/CustomFieldService.cs) combine tenant definitions with current grants, and [metadata responses](../src/Modules/Metadata/Features/MetadataEndpoints.cs) use `no-store`. Exclude membership, permissions, credentials, capabilities, field rules, sensitive content, [search results and counts](cross-module-search.md), and any value whose stale use could delay revocation or affect write validation.

## Conditions for a future experiment

- Keep authorization in the source module before every lookup, including direct Wolverine calls. Reject missing tenant or identity before Redis. Reject candidates whose output varies by caller or contains restricted fields.
- Use a bounded key such as `opennexus:{environment}:v1:{tenantId}:{kind}:{revision}`. Use trusted scope, canonical tenant UUID, a fixed allowlisted kind and an authoritative source revision. Never embed caller input or credentials. Verify tenant, kind, schema and revision on decoded values. Treat mismatches as misses.
- Advance the non-reused revision atomically with every relevant source write, including deletion and recreation. Read the current revision from the primary after authorization. Fill only from committed data matching that revision. Late fills remain under the previous key. A request observing a revision before a concurrent commit may finish on the earlier snapshot. If version checks cost as much as the original read, stop.
- Use a proposed absolute 60-second TTL set with the value, without sliding expiry or negative caching. Revision changes invalidate old entries immediately for subsequent reads. Expiry bounds retention of unreachable keys. No correctness dependency on eviction notifications or asynchronous delivery.
- Missing Redis, malformed values, timeout or failed fills must preserve the authorized source result. Use one bounded attempt within the request deadline, bypass repeated failures and propagate caller cancellation. Never serve stale entries on source or authorization failure. Keep source writes independent of Redis. Record aggregate timing, hit, miss and fallback counts without keys, values or identities.

## Evidence required before adoption

These are future checks for a named candidate. No cache tests or performance claims apply today.

| ID | Verification with disposable dependencies |
| --- | --- |
| AC-01 | Warm tenant A, then request the same kind and revision as tenant B. Check separate keys and results, including a deliberately misplaced value. Revoke a grant and repeat with the same JWT in a fresh scope. Assert denial before lookup. |
| AC-02 | Pause an old fill, commit an update from another scope, release the fill and read from a second host. Verify the committed value immediately. Repeat for deletion, recreation and rollback. Verify hits never extend TTL. |
| AC-03 | Compare bypass, Redis offline, slow responses and corrupt entries against direct reads. Assert equivalent authorized results, bounded fallback, cancellation and successful independent writes. Fail closed if access or the source cannot be established. |
| AC-04 | Agree on a latency or database-load target before testing. Compare uncached, cold, warm and outage runs at the same tenant mix, concurrency and write rate. Include authorization and revision reads. Report p50/p95/p99, database work, hit rate, memory and fallback cost. Proceed only if the target is met without correctness or availability regressions. |
