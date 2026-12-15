# SEARCH-01 — Cross-module search

**Partial.** The intended MVP lets a tenant member find a readable record by its label and open it through the owning API. Search coordinates a read. Each source owns visibility, matching and display. The API for OpenNexusWeb supports the first two kinds only. The panel itself is separate work. No new grants, migrations or infrastructure are needed.

## OpenNexusWeb contract

Send `POST /api/search` with a signed human bearer token and `Content-Type: application/json`. The [endpoint](../src/Host/OpenNexusApi/SearchEndpoint.cs) is a read. Its OpenAPI operation is `SearchNames`. Keep the term and opaque cursor in the UTF-8 JSON body. URLs can appear in access logs.

```json
{"term":"Atlas","limit":20,"cursor":null}
```

- The body is limited to 8192 bytes. Supply a literal substring of 2–100 UTF-16 code units after trimming. Preserve case and diacritics. For example, `Łódź`, `łódź` and `Lodz` are distinct. Limit is optional, defaults to 20 and accepts 1–50. Omit the cursor on the first request or send null. Unknown fields including `includeTotal` and `tenantId` are invalid.
- An active human member sees Customer names with `customers.read` and Contact full names with `contacts.read`. An active member with neither grant receives an empty page. No email, related IDs, snippets, counts or per-source diagnostics are returned.
- A successful page has `Cache-Control: no-store`. Render labels as text. Use the exact kind `Customer` or `Contact` and UUID for `GET /api/customers/{id}` or `GET /api/contacts/{id}`. Both detail APIs recheck access. For example, a final page can look like this.

```json
{"items":[{"kind":"Contact","id":"82fbc4ce-71fc-4d16-9e4f-e1c0a47569c4","label":"Atlas Jones"}],"nextCursor":null}
```

Results follow Customer then Contact order, with ascending UUIDs within each kind. Only a non-null `nextCursor` indicates another authorized hit. Return it unchanged as `cursor` with the same term and limit. Reset pagination when the term, limit, user or tenant changes. Cursors expire after 15 minutes and are bounded to 1024 ASCII characters. Authorization is current per request even with the same token.

Expect 400 for validation or an unusable cursor, 401 for missing or invalid credentials, 403 for machines or inactive membership, 413 for oversized input and 415 for unsupported content type. After HTTP authentication the endpoint passes a five-second cooperative cancellation budget through body reading and query dispatch and checks it again before returning the page. A search timeout returns 504 without partial hits. Discard stale requests and avoid logging bodies, results, credentials or cursors.

[HTTP integration tests](../tests/OpenNexusApi.Tests/Integration/NameSearchHttpTests.cs) check signed requests, request and response diagnostics, OpenAPI, JSON size limits, tenant isolation for the same actor, diacritics and same-token revocation. [Additional tests](../tests/OpenNexusApi.Tests/Integration/NameSearchTests.cs) cover API keys and a blocked second source.

## Internal prototype

Call [SearchQuery](../src/Host/OpenNexusApi/SearchQuery.cs) through a fresh authenticated Wolverine scope per page. Its local access declaration combines active membership and human identity. The host consumes [Customer](../src/Modules/Customers/PublicContracts/ICustomerNameSearch.cs) and [Contact](../src/Modules/Contacts/PublicContracts/IContactNameSearch.cs) public contracts. Both [Customer reads](../src/Modules/Customers/Features/SearchCustomerNames.cs) and [Contact reads](../src/Modules/Contacts/Features/SearchContactNames.cs) independently require the corresponding human read grant through Wolverine. The middleware and permission catalog are unchanged.

The default `IncludeTotal = true` preserves the exact-count experiment and its per-source PostgreSQL repeatable-read transaction. For navigation only, pass `IncludeTotal: false`. Each needed source then executes a single limited statement under its own statement snapshot. The result carries `Total = null` even for an empty page. No permissions or middleware change between modes.

The count preference does not affect order or cursor validity. Either mode can resume the other's protected position. Compare the subsequent hits and end of traversal because encryption randomizes token bytes. Both modes reauthorize every page. The handler starts a five-second cancellation budget after middleware and passes it to each needed source. Each direct source handler also caps its own database work at five seconds. Cancellation is cooperative and cleanup can take longer. No partial page is returned. ASP.NET Core Data Protection binds a 15-minute cursor to the versioned order and a digest of the caller, tenant, trimmed term and limit. Losing the key requires a fresh search.

Exact counts are experimental. In one local Release run, four sequential one-hit pages over four matching rows took 111 ms including authentication and counts. The blocked second source test cancelled after five seconds. This small fixture cannot establish capacity. See the [synthetic count comparison](#synthetic-count-comparison) for the cost of the internal comparison mode. Removing the prototype requires no data rollback.

## Current contracts and proposed scope

[ICustomerLookup](../src/Modules/Customers/PublicContracts/ICustomerLookup.cs) checks existence. [IContactLookup](../src/Modules/Contacts/PublicContracts/IContactLookup.cs) also returns an ID and optional customer ID. Neither authorizes search or supplies labels. Activities and Sales have no equivalent public search contract. Existing lists use independent filters, ordering, totals and offset pages. Combining those pages would lose matches and expose unnecessary fields.

Rows below give the proposed fixed kind order. The last column is the complete allowlist for both matching and display. Each record contributes one hit.

| Source read path | Required grant | Current list search | Proposed label |
| --- | --- | --- | --- |
| [Customer](../src/Modules/Customers/Features/GetCustomers/CustomerQueries.cs) | `customers.read` | Name or email | Name |
| [Contact](../src/Modules/Contacts/Features/ContactRequests.cs) | `contacts.read` | Full name or email | FirstName + one space + LastName |
| [Activity](../src/Modules/Activities/Features/ActivityRequests.cs) | `activities.read` | Subject or description | Subject |
| [Opportunity](../src/Modules/Sales/Features/Opportunities/OpportunityRequests.cs) | `sales.opportunities.read` | Title | Title |
| [Quote](../src/Modules/Sales/Features/Documents/DocumentRequests.cs) | `sales.quotes.read` | Title or number | Number |
| [Order](../src/Modules/Sales/Features/Documents/DocumentRequests.cs) | `sales.orders.read` | Title or number | Number |

[Pipeline](../src/Modules/Sales/Features/Pipelines/PipelineRequests.cs) name search requires `sales.pipelines.read` and stays in Sales. Exclude stages, relationship traversal, linked IDs and filters (including the opportunity contact filter requiring `contacts.read`). Never match or return other columns, emails, descriptions, amounts, lines or Custom Fields, even for Owners. Existing schema-based field redaction, list contracts and detail checks remain unchanged. Labels can contain personal or confidential text. Treat them as protected data.

## First slice and approval

The approved panel scope is human-only Customer and Contact name navigation. Additional record types, machine access and HTTP totals require separate decisions. UI implementation belongs to OpenNexusWeb. Ranking, fuzzy search, snippets, suggestions and caching remain out of scope.

## Proposed query and visibility

- Invoke `SearchQuery(term, limit = 20, cursor = null, includeTotal = true)` inline via scoped Wolverine `InvokeAsync<SearchPage>`. Return `{items: [{kind, id, label}], total, nextCursor}`. No per-source diagnostics. Send no cascading messages. This read changes no aggregate, audit or Outbox state.
- Require both a human identity and active membership before FluentValidation, including direct bus calls. [Middleware](../src/Platform/OpenNexus.Platform.Application/ApplicationRequestMiddleware.cs) must enforce both flags. Use [RequestAccess](../src/Platform/OpenNexus.Platform.Application/Requests.cs) with both requirements because membership alone allows machines. Take tenant and actor only from verified context. Reject unauthenticated callers and deny missing or inactive membership and API keys. Never accept scope, permissions or source names from request fields, headers or a cursor.
- Use a small BCL-only public source contract per registered kind accepting the normalized term, seek position bounded take and count preference, returning typed rows and a nullable 64-bit total. Keep Wolverine requests in implementations. Each source adapter invokes its own typed `HumanPermissionRequest` query through the bus with the grant above, even when called directly. Keep tenant filters and source record and field policy inside the owning module. No shared DbContext, foreign entities or registry of arbitrary columns.
- For active members skip kinds without their current grant, contributing zero even to lookahead. No readable kinds yields an empty page with total zero when requested. Direct unauthorized source calls fail. Unexpected denial, unavailable Directory or source failure aborts the whole query without partial data or continuation. [Directory](../src/Modules/Directory/Services/DirectoryAccessService.cs) caches access within a request. Use a fresh scope per page. Revocation committed before the next access lookup applies even with the same JWT. An in-flight response can reflect earlier access. Reauthorize every detail read.
- Inside each source constrain tenant, readable records and readable label fields before matching, counting, sorting, seeking or taking rows. Apply this rule to any future snippets, facets and suggestions too. Exclude a record if the label cannot be read. Metadata capabilities and existence checks cannot authorize a hit. Keep terms, labels, identities, cursors and raw errors out of logs. Use fixed failure codes and aggregate duration metrics. Keep HTTP results non-cacheable.

## Bounded pages

Trim once and require 2–100 characters, limit 1–50 and cursor at most 1024 bytes. Reject invalid input before source reads. Use parameterized case-sensitive literal substring matching, including literal `%` and `_`. Order by fixed kind rank then PostgreSQL UUID ascending. Seek strictly after the last returned pair. Trimmed term and limits must also be validated at source entry.

Visit each enabled readable kind at most once in rank order. With exact totals, count all authorized matches before seek, including earlier kinds. Within each source use one consistent read snapshot for count and rows. Only fetch enough rows to reach **limit + 1 across all kinds**, using SQL limits. Only the exact mode issues count-only requests (take zero) for earlier kinds and after filling lookahead. Navigation skips Customers after a Contact cursor and skips Contacts when Customers already supplied the extra row. Exactly limit Customer hits still require checking readable Contacts for that extra row. Source take is bounded to 0–51. Sum requested counts and emit a cursor only for an extra authorized row, anchored to the last emitted hit. No cross-module or cross-page snapshot is promised. Deletions and lost access disappear on reread. New matches behind the cursor require a fresh search.

Use an opaque authenticated and encrypted cursor binding version, order, tenant, issuer/subject identity, normalized term, limit, last pair and a 15-minute expiry. Use fixed-size digests for variable inputs. Reject malformed, expired, changed-query or foreign cursors uniformly. Recompute visibility on every page even when the previous kind is now denied. A cursor grants no access.

## Storage and failure boundaries

**Prefer source PostgreSQL reads.** Committed edits and deletes are visible on the next fresh read without a rebuild. There is no shared index to synchronize. Measure query plans on large tenants for tenant/ID seeks and sparse and common substrings. A row limit cannot bound scans or exact counts. Propagate cancellation, enforce a finite request deadline and fail cleanly on timeout. Review source-owned indexes against measured plans before any migration.

**Alternative if scans become costly.** A separate PostgreSQL projection adds duplicate protected data and lag. Key by tenant, kind and record ID with only approved label and ordering/version metadata. Use [durable change notifications](audit-reliable-events.md) as invalidations. Serialize refresh per key, reread current source state through a restricted module contract and atomically upsert or remove with deduplication. Missing or deleted records remove the document. Replayed and reordered changes must never resurrect deleted data.

A delayed projection can miss new matches. Each source must intersect candidates with live authorized rows and recheck current labels before counting or paging. Never return stale labels or filter an already limited global page. If that intersection cannot be guaranteed, use live reads. Rebuild into an isolated tenant generation from authorized source exports, capture concurrent changes before scanning, replay through a verified cutover boundary and switch atomically. Retain live reads on rebuild failure, excessive lag or outage. Define a lag budget and prove replay and tenant isolation before adopting this option. No external engine or vector service is required.

## Acceptance plan

[NameSearchTests](../tests/OpenNexusApi.Tests/Integration/NameSearchTests.cs) exercise the first two kinds through signed authentication, scoped Wolverine and disposable PostgreSQL. They cover same-token revocation, machine denial, cursor binding, SQL limits, name-only projections, unchanged audit, Outbox and outgoing envelope counts, and edits and deletion after a timeout. The wider matrix remains open for additional kinds and any projection.

| ID | Observable result and verification |
| --- | --- |
| AC-01 | Seed two tenants with overlapping labels and distinct markers. Compare items, totals and continuation with and without foreign matches at limit 1. A foreign cursor fails. Verify no data, audit or Outbox writes. |
| AC-02 | Give two members disjoint grants. Seed hidden hits before, between and after readable ones. Assert full visible pages and exact totals, no hidden lookahead or snippets. Match only excluded fields and expect zero. Test each Sales grant independently. |
| AC-03 | Following [Directory access tests](../tests/OpenNexusApi.Tests/Integration/DirectoryAccessTests.cs), revoke one grant between pages. Reuse the identical JWT and cursor in a fresh scope. Only remaining readable hits count or appear. Deny the old detail and direct source read. Disable membership and deny the whole query. |
| AC-04 | Walk equal labels across kinds with limits 1 and 50. Check deterministic UUID order, no duplicates or gaps on unchanged data and null final cursor. Tamper, expire, change actor, term or limit and expect uniform rejection. Check literal wildcards and input bounds. |
| AC-05 | Rename and delete between requests. Verify updated matches and totals. Inject a timeout and assert no partial page. Check human and membership denial before invalid input, protected logs and SQL bounds. Run module dependency checks. |
| AC-06 | Only for a future projection, delay, duplicate and reorder updates and deletes during a tenant rebuild. Verify no stale disclosure after revocation, no resurrection, no changes to another tenant and correct live fallback after failed cutover. |

## Synthetic count comparison

**Keep exact totals experimental.** If clients only need navigation, prefer a bounded page with a continuation indicator for a future contract. If they require exact totals, first agree on a latency budget and measure concurrent requests at the expected tenant sizes and match rates. Retain source authorization for both counts and lookahead. The original experiment below compared SQL replays. The [signed navigation comparison](#signed-navigation-comparison) also exercises the new mode through Wolverine.

### Results

Local Release run on 2026-12-14 with PostgreSQL 17.12 on tmpfs, a two-CPU quota and 8 GiB memory limit. Times are medians in milliseconds per request or SQL replay. N is the generated row count **per tenant per source**. Total and returned rows belong to the authorized tenant. Total is measured before the cursor.

| N | Term | Page | Total | Rows | Signed query | SQL count + seek | SQL seek only |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: |
| 10,000 | ForeignOnly | First | 0 | 0 | 33.79 | 13.62 | 7.85 |
| 10,000 | Common | First | 10021 | 20 | 24.51 | 6.77 | 0.58 |
| 10,000 | Common | Deep | 10021 | 20 | 25.57 | 9.50 | 1.43 |
| 10,000 | Rare | First | 41 | 20 | 33.95 | 17.20 | 13.73 |
| 10,000 | Rare | Deep | 41 | 4 | 19.94 | 7.54 | 1.12 |
| 100,000 | ForeignOnly | First | 0 | 0 | 151.50 | 118.68 | 91.46 |
| 100,000 | Common | First | 100021 | 20 | 86.35 | 59.89 | 1.16 |
| 100,000 | Common | Deep | 100021 | 20 | 78.60 | 66.18 | 10.10 |
| 100,000 | Rare | First | 221 | 20 | 64.42 | 53.56 | 8.16 |
| 100,000 | Rare | Deep | 221 | 13 | 62.11 | 51.54 | 8.33 |

At 100,000 rows the common first page took 59.89 ms with both counts and 1.16 ms for the same bounded SQL reads alone. For the foreign-only term even the latter took 91.46 ms. A row limit bounds output but can still require scanning many candidates to prove the page is empty.

Separate `EXPLAIN (ANALYZE, BUFFERS, TIMING OFF, FORMAT JSON)` runs after timing help explain this difference. At the larger scale the Customer first-page index scan under Limit recorded 45 shared block accesses for Common, 11,483 for Rare and 100,772 for ForeignOnly. Each count recorded 3,279 accesses with Gather below Aggregate. These are root shared hits plus reads, including repeated visits. They measure neither distinct disk blocks nor end-to-end latency.

### Reproduction

From `api` with the repository SDK and Docker running Linux containers, run the [measurement test](../tests/OpenNexusApi.Tests/Integration/NameSearchMeasurement.cs) in Bash.

```bash
SEARCH_MEASURE=full dotnet test tests/OpenNexusApi.Tests -c Release \
  --filter FullyQualifiedName~NameSearchMeasurement --logger 'console;verbosity=detailed'
```

1. The disposable fixture applies existing migrations. Only the measurement fixture uses memory-backed PostgreSQL storage. The test inserts 21 synthetic Contacts matching both terms around 90% of UUID order (prefix `e6666666`). It obtains real protected continuation tokens after the twentieth Contact, then populates both sides of that position. Deep pages skip all Customer hits while retaining their counts. This models resumption without timing traversal of earlier pages.
2. Generate deterministic UUIDs for two tenants, first to 10,000 and then to 100,000 per table. The 21 extra Contacts remain. Common matches half the generated local labels and Rare matches one in a thousand. Every foreign label matches both and ForeignOnly. Load and analyze outside timing with a 30-second statement limit. The signed handler retains its five-second budget. SQL replay has a five-second limit per statement.
3. For each case, capture the actual EF commands and typed parameters from both modules during a signed search. Each signed column measures fresh scopes, JWT authentication, Directory, Wolverine, source reads, result handling and cursor processing. Exact mode also includes the source transactions. The measurement bypasses HTTP. Replay the captured commands sequentially on one open connection against unchanged data, then compare with replay omitting only the two count statements. Both SQL columns include client round trips and ID reads. They exclude authorization, explicit snapshot transactions and application processing. The original baseline measured only the exact mode through the application.
4. Check expected totals, ordered page IDs and lookahead (20 hits plus at most one extra). Discard one warm-up per mode and reverse the mode order on alternate rounds. The current test reports nine-sample medians for signed exact, signed navigation, SQL with counts and SQL without counts, in that order. Without the environment flag, CI runs a 1,000-row correctness check with one measured round and no timing thresholds.

The sample uses short generated labels, equal tenant sizes, warm caches, one caller and no concurrent mutations. Plans, CPU contention and data distribution can change results. The measurements do not establish production capacity, cold-storage costs or tail latency.

## Signed navigation comparison

The same Release test now measures both modes through the scoped Wolverine entry point. These are paired results from a new run on PostgreSQL 17.12 with the [synthetic fixture and procedure](#reproduction) above. Each value is the median of nine signed requests in milliseconds. Compare within this run because the earlier SQL replay excluded application costs.

| N | Term | Page | Exact | Navigation |
| ---: | --- | --- | ---: | ---: |
| 10,000 | ForeignOnly | First | 33.53 | 24.07 |
| 10,000 | Common | First | 20.81 | 8.01 |
| 10,000 | Common | Deep | 28.50 | 9.75 |
| 10,000 | Rare | First | 35.66 | 26.97 |
| 10,000 | Rare | Deep | 22.35 | 10.36 |
| 100,000 | ForeignOnly | First | 218.60 | 135.73 |
| 100,000 | Common | First | 62.45 | 8.39 |
| 100,000 | Common | Deep | 62.33 | 16.48 |
| 100,000 | Rare | First | 56.34 | 16.36 |
| 100,000 | Rare | Deep | 57.16 | 16.46 |

During capture the test requires the navigation SQL sequence to match the exact mode's limited statements and contain no COUNT. The common first page reads only Customers. Deep pages read only Contacts. Both modes returned the same ordered authorized hits and continuation availability across all ten cases. Separate signed tests cross modes during traversal, revoke a grant with the original JWT and cursor, reject machines and check logs for query and cursor disclosure. An anonymous call fails before validation with no EF command logged.

Navigation reduced median time in this sample, especially on common first pages. Even without counts, the larger foreign-only case took 135.73 ms to establish an empty result. Keep exact totals optional for evaluation. Concurrent load and acceptable tail latency remain open.
