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

## Implementation decisions still open

[Customer](../src/Modules/Customers/PublicContracts/ICustomerLookup.cs) and [contact](../src/Modules/Contacts/PublicContracts/IContactLookup.cs) lookups address individual IDs. Before implementation agree on a bounded, set-based contract between owners and prove snapshot consistency and query cost on PostgreSQL. Avoid cross-module DbContext access, unbounded ID lists, per-row lookups and merging already paged lists. If required access or source reads fail, fail the request without partial rows or totals. Propagate cancellation.

Decide how to enforce both mandatory grants before validation given the middleware’s single permission check. Confirm the proposed projection, contact fallback and human-only scope before exposing the route. Any future assignee or record-level policy belongs to a separate decision. No new grants, schema, writes, events or changes to existing lists are proposed.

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
