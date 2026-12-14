# SEARCH-01 — Cross-module search

**Partial.** The intended MVP lets a tenant member find a readable record by its label and open it through the owning API. Search coordinates a read. Each source owns visibility, matching and display. The internal prototype covers the first two kinds only. It adds no route, grant, migration or infrastructure.

## Internal prototype

Call [SearchQuery](../src/Host/OpenNexusApi/SearchQuery.cs) through a fresh authenticated Wolverine scope per page. Its local access declaration combines active membership and human identity. The host consumes [Customer](../src/Modules/Customers/PublicContracts/ICustomerNameSearch.cs) and [Contact](../src/Modules/Contacts/PublicContracts/IContactNameSearch.cs) public contracts. Both [Customer reads](../src/Modules/Customers/Features/SearchCustomerNames.cs) and [Contact reads](../src/Modules/Contacts/Features/SearchContactNames.cs) independently require the corresponding human read grant through Wolverine. The middleware and permission catalog are unchanged.

Each source uses a short PostgreSQL repeatable-read transaction. The handler starts a five-second cancellation budget after middleware and passes it through both calls. Each direct source handler also caps its own database work at five seconds. Cancellation is cooperative and cleanup can take longer. No partial page is returned. ASP.NET Core Data Protection binds a 15-minute cursor to the versioned order and a digest of the caller, tenant, trimmed term and limit. Losing the key requires a fresh search.

Exact counts are experimental. In one local Release run, four sequential one-hit pages over four matching rows took 111 ms including authentication and counts. The blocked second source test cancelled after five seconds. This small fixture cannot establish capacity. Measure sparse and common searches at realistic tenant sizes before committing to a public contract. Removing the prototype requires no data rollback.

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

Start with a single internal query over Customer and Contact names in PostgreSQL. This exercises independent grants and a page crossing module boundaries with two sources. Prove AC-01 through AC-05 for those kinds before adding Activity and the three Sales kinds and repeating the suite. No UI, public route, ranking, fuzzy search, snippets, suggestions or cache in the first slice.

Product and security owners should approve which labels can be discovered together (especially free text), whether machine clients may participate and whether callers need exact totals at their measured cost. The design below proposes human-only access and exact totals. Public exposure needs a separate client contract review. Index technology can wait for measurements.

## Proposed query and visibility

- Invoke `SearchQuery(term, limit = 20, cursor = null)` inline via scoped Wolverine `InvokeAsync<SearchPage>`. Return `{items: [{kind, id, label}], total, nextCursor}`. No per-source diagnostics. Send no cascading messages. This read changes no aggregate, audit or Outbox state.
- Require both a human identity and active membership before FluentValidation, including direct bus calls. [Middleware](../src/Platform/OpenNexus.Platform.Application/ApplicationRequestMiddleware.cs) must enforce both flags. Use [RequestAccess](../src/Platform/OpenNexus.Platform.Application/Requests.cs) with both requirements because membership alone allows machines. Take tenant and actor only from verified context. Reject unauthenticated callers and deny missing or inactive membership and API keys. Never accept scope, permissions or source names from request fields, headers or a cursor.
- Use a small BCL-only public source contract per registered kind accepting the normalized term, seek position and bounded take, returning typed rows and a 64-bit total. Keep Wolverine requests in implementations. Each source adapter invokes its own typed `HumanPermissionRequest` query through the bus with the grant above, even when called directly. Keep tenant filters and source record and field policy inside the owning module. No shared DbContext, foreign entities or registry of arbitrary columns.
- For active members skip kinds without their current grant, contributing zero even to lookahead. No readable kinds yields an empty page with total zero. Direct unauthorized source calls fail. Unexpected denial, unavailable Directory or source failure aborts the whole query without partial data or continuation. [Directory](../src/Modules/Directory/Services/DirectoryAccessService.cs) caches access within a request. Use a fresh scope per page. Revocation committed before the next access lookup applies even with the same JWT. An in-flight response can reflect earlier access. Reauthorize every detail read.
- Inside each source constrain tenant, readable records and readable label fields before matching, counting, sorting, seeking or taking rows. Apply this rule to any future snippets, facets and suggestions too. Exclude a record if the label cannot be read. Metadata capabilities and existence checks cannot authorize a hit. Keep terms, labels, identities, cursors and raw errors out of logs. Use fixed failure codes and aggregate duration metrics. Require no-store for any future HTTP response.

## Bounded pages

Trim once and require 2–100 characters, limit 1–50 and cursor at most 1024 bytes. Reject invalid input before source reads. Use parameterized case-sensitive literal substring matching, including literal `%` and `_`. Order by fixed kind rank then PostgreSQL UUID ascending. Seek strictly after the last returned pair. Trimmed term and limits must also be validated at source entry.

Visit each enabled readable kind once in rank order. Count all authorized matches before seek, including earlier kinds. Within each source use one consistent read snapshot for count and rows. Only fetch enough rows to reach **limit + 1 across all kinds**, using SQL limits. Use a count-only request (take zero) for earlier kinds and after filling lookahead. Source take is bounded to 0–51. Sum counts and emit a cursor only for an extra authorized row, anchored to the last emitted hit. No cross-module or cross-page snapshot is promised. Deletions and lost access disappear on reread. New matches behind the cursor require a fresh search.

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
