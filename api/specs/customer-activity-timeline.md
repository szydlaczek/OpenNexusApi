# CRM-02 · Activity timeline for one customer

**Planned proposal** for Activities, Customers and Contacts. No endpoint exists for this combined read. The first slice answers “which activities belong to this customer through today's links?” It does not reconstruct historical ownership.

## Current contracts

- [Customer detail](../src/Modules/Customers/Features/GetCustomers/CustomerQueries.cs) and [contact reads](../src/Modules/Contacts/Features/ContactRequests.cs) require their respective read permissions. A contact can have no customer. Its active flag is an optional list filter.
- [Activity reads](../src/Modules/Activities/Features/ActivityRequests.cs) use `activities.read`. The list filters exact `customerId` and `contactId` independently and sorts by due date first. [Storage](../src/Modules/Activities/Persistence/ActivitiesDbContext.cs) permits at most one target. A customer filter therefore misses activities attached to its contacts.
- The [existing lists and writes](contacts-activities.md) keep their contracts. The following checks apply only to the proposed timeline. Existing module reads provide no assigned-salesperson isolation.

## Proposed read and disclosure rules

Propose `GET /api/customers/{customerId}/activity-timeline` with only `page` (default 1) and `pageSize` (default 20). Use [platform bounds](../src/Platform/OpenNexus.Platform.Application/RequestValidation.cs) of 1–1,000,000 and 1–100 respectively. Reject an empty GUID or invalid page input with 400 after both mandatory grant checks.

Require authenticated HTTP and a scoped Wolverine query. Use [human request policy](../src/Platform/OpenNexus.Platform.Application/Requests.cs) for `activities.read` and enforce the additional checks inside the application path, including direct dispatch. On every page resolve current Directory access for verified issuer and subject in the validated tenant. Never derive scope or grants from the customer ID, prior pages or cached client permissions. Follow [middleware ordering](../src/Platform/OpenNexus.Platform.Application/ApplicationRequestMiddleware.cs).

| Condition in evaluation order | Observable result |
| --- | --- |
| Missing or invalid authentication | 401 |
| Authenticated machine, missing tenant scope, inactive or missing membership | 403 before customer lookup |
| Missing `activities.read` or `customers.read`, including both missing | 403 for every well-formed ID, without probing existence or returning counts |
| Customer absent or outside the tenant's readable customer set | Same 404, even with `contacts.read` |
| Visible customer, no `contacts.read` | 200 with direct activities only. Skip contact lookup entirely. No omitted count, placeholder or flag indicating hidden matches. |
| Visible customer, all three grants | 200 with direct and eligible contact activities combined |

## Selection and consistency

1. In one tenant, select readable activities directly targeting this customer. Include all kinds and states. Only with current `contacts.read`, also select readable activities targeting a readable contact whose current `CustomerId` equals this customer. Include inactive contacts while they remain readable. Exclude unlinked activities, unattached contacts, missing targets and other customers. Never infer a match from names, text or opportunities.
2. Apply all source visibility and relationship predicates before counting or paging. Collapse matches by tenant and activity ID. Compute `totalCount` and page from the same authorized set and consistent relationship snapshot within the request. Sort globally by `CreatedAt DESC, Id DESC` using PostgreSQL UUID order for ties, then skip and take once.
3. Return [paged results](../src/Platform/OpenNexus.Platform.Core/Contracts/PagedResult.cs) with only `id`, `subject`, `kind`, `status` and `createdAt` per [activity](../src/Modules/Activities/Contracts/ActivityContracts.cs). No contact details, description or Custom Fields. Empty sets return `items: []` and zero total. Past the last page retain the authorized total. Use `Cache-Control: no-store` and keep content out of ordinary logs.

A committed contact move transfers its linked activities on the next request. Clearing the link removes them from both timelines. A permitted activity relink or deletion likewise follows current state. Direct rows are independent of contact moves. Recheck grants even with the same JWT. No guarantee spans separate page requests or retracts an already delivered response. Offset pages can shift after changes. Restart at page one after known changes. On tenant or identity switch discard items, counts and paging state, ignore late responses and resolve the customer again in the new scope.

## Technical proposal for review

**Use one Activities read transaction and two narrow, owner-maintained PostgreSQL views.** This is a proposed database contract requiring approval and future migrations. No such views are installed by this plan.

### Evidence and boundary

The [customer](../src/Modules/Customers/PublicContracts/ICustomerLookup.cs) and [contact](../src/Modules/Contacts/PublicContracts/IContactLookup.cs) lookup contracts address individual IDs. Neither exposes a set of links.

- [Customers](../src/Modules/Customers/CustomersModule.cs), [Contacts](../src/Modules/Contacts/ContactsModule.cs) and [Activities](../src/Modules/Activities/ActivitiesModule.cs) use the same `Postgres` connection setting with separate contexts. [Composite foreign keys](../src/Modules/Activities/Persistence/Migrations/20261208061015_InitialActivities.cs) already cross schemas with tenant IDs. They enforce link integrity and confer no read permission.
- [Search](../src/Host/OpenNexusApi/SearchQuery.cs) composes guarded public contracts. [Contact search](../src/Modules/Contacts/Features/SearchContactNames.cs) and [customer search](../src/Modules/Customers/Features/SearchCustomerNames.cs) dispatch typed Wolverine requests and use `RepeatableRead` for each source's count and page. Their separate snapshots and fixed source order cannot supply one chronological page during a contact move. Reject stitching those pages or enumerating all matching contact IDs.
- [Customers](../src/Modules/Customers/Persistence/CustomersDbContext.cs) has a `(TenantId, Id)` alternate key. [Contacts](../src/Modules/Contacts/Persistence/ContactsDbContext.cs) indexes `(TenantId, CustomerId)` and uniquely indexes `(TenantId, Id, CustomerId)`. [Activities](../src/Modules/Activities/Persistence/ActivitiesDbContext.cs) indexes each target with tenant first. These are candidate access paths. None establishes the combined creation order or bounds exact count cost.

### Proposed execution

1. Keep the [single-permission middleware](../src/Platform/OpenNexus.Platform.Application/ApplicationRequestMiddleware.cs) and `HumanPermissionRequest` for `activities.read`. In the scoped handler, require active membership and both mandatory grants from current access before invoking page validation locally or probing a customer. Avoid automatic paging validation on this outer message so a missing customer grant cannot yield a validation oracle. Derive optional contact access there, never from request flags. Apply the same path to direct bus calls.
2. Customers would expose only `(TenantId, Id)` and Contacts only `(TenantId, Id, CustomerId)` through versioned views in their own schemas. Map local keyless read types in Activities. Keep existing activity query filters and add explicit tenant filters on both mappings. Views do not inherit EF filters or authorize callers. Keep mappings internal, with no access to another owner's DbContext. If source visibility becomes actor-specific, block use until owners can enforce it here.
3. Start one read-only `REPEATABLE READ` transaction on the Activities connection. Check customer visibility first in that snapshot. Build the direct predicate on tenant and customer. Only when authorized, extend it with `OR EXISTS` against the contact view matching the activity tenant, contact ID and requested customer. Generate separate SQL shapes so direct-only SQL never references Contacts. One outer activity row and an existence test preserve uniqueness without materializing contact IDs.
4. Count and page the same filtered query in that transaction, retaining the count even for an empty page. Apply the order and projection above. Use one finite deadline across the read, propagate cancellation and discard partial results on failure. The first data read fixes the relationship snapshot. Directory authorization precedes it and is not atomic with it. A new request rechecks access and takes a fresh snapshot.

### PostgreSQL evidence and remaining checks

A disposable PostgreSQL 17.12 experiment used two synthetic tables, one link view, two contacts and five activities including foreign and unlinked rows. A role without view access counted one direct row. After granting view access, a read-only repeatable-read transaction counted two matches. A second session committed a contact move before the ordered select. That select still returned both tied rows in descending UUID order. After commit the same select returned one. This checks SQL semantics only. It measures neither application authorization nor query cost.

Before implementation approval, agree on the SQL contract exception to [module boundaries](../AGENTS.md), owner migration and rollback order (views before consumer, retire consumer before dropping views), local validation ordering and acceptable latency for exact totals. Keep the product decisions below open. Before shipping, extend AC-01 through AC-06 on migrated PostgreSQL.

- Capture SQL commands for signed HTTP and scoped bus reads. Without the contact grant assert zero contact references across lookup, count and page. Repeat after revocation with the same token. Verify missing mandatory grants beat invalid paging.
- With equal timestamps across branches and page size one, compare ordered IDs and totals to a fixed authorized fixture including foreign rows. Pause after count using a command interceptor, commit a permitted move on a second connection, resume and check old page plus old total, then both customers on fresh requests.
- Compare `EXPLAIN (ANALYZE, BUFFERS)` for both shapes at low and high fan-out, first and deep pages, including exact count. Measure end-to-end latency separately and verify cancellation releases the transaction. Defer any index proposal until measured.

## Open product decisions

Confirm the proposed projection, contact fallback and human-only scope before exposing the route. Any future assignee or record-level policy belongs to a separate decision. No new grants, schema, writes, events or changes to existing lists are proposed.

## Acceptance criteria for future implementation

Extend the [integration suite](../tests/OpenNexusApi.Tests/Integration/ContactsActivitiesApiTests.cs) with disposable PostgreSQL, signed human identities and scoped bus calls. These tests are planned.

| ID | Exercise | Required observation |
| --- | --- | --- |
| AC-01 | Execute every access row over HTTP and repeat protected reads through the bus. Remove each grant separately and revoke membership between requests with the same JWT. | Match the matrix on the next read. Denied bus calls return no data. Without contact access, adding hidden rows leaves response and total unchanged and issues no contact query. |
| AC-02 | Seed direct, active and inactive contact, unrelated, unlinked and foreign rows. Compare the timeline with the original customer-filtered activity list. | Only the timeline combines eligible links. Each activity occurs once. The original list still returns only direct rows. |
| AC-03 | Interleave newest hidden matches and equal creation times across both branches. Read pages of size one twice on unchanged data and request one page past the end. | Exact authorized total on each page, deterministic UUID tie order, no gaps or duplicates. Out-of-range inputs yield 400. |
| AC-04 | Move a contact between two customers, then detach it. Relink a separate activity through an allowed write. | Fresh reads of both customers reflect each committed change, with unaffected direct activities intact. |
| AC-05 | Switch tenants mid-page with access to both. Delay the old response. Request the old customer ID in the new tenant. | Return 404 for the foreign ID. The consuming view keeps no stale rows, counts or page position. |
| AC-06 | Fail the authorized contact source and inspect successful and failed reads. | No partial success, extra fields, writes or published events. |
