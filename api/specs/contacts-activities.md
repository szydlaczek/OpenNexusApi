# Contacts and Activities API

Status: completed
Owners: Contacts and Activities bounded contexts.

## Goal and scope

Add the requested Contacts and Activities stage if absent. Inspection confirmed neither module existed. Deliver API-only modules following the current DDD, Wolverine, tenant, permission and Custom Fields conventions, then commit the completed changes as requested.

Contacts represent people: first/last name, optional email, phone, job title, active state and optional customer link. Activities represent `Task`, `Note`, `Call` or `Meeting`: subject, description, status, optional due/start/end times and an optional link to either a customer or a contact. An activity may also have no linked record. Both modules support registered metadata, tenant Custom Fields and scalar Custom Fields filters.

Assumptions: customer and contact links are optional; an activity has at most one target. No frontend, invitations, assignee/calendar integration, recurrence, reminders, notifications, attachments or reliable external event delivery are included.

## API contracts

- GET/POST `/api/contacts`; GET/PUT/DELETE `/api/contacts/{id}`.
- GET/POST `/api/activities`; GET/PUT/DELETE `/api/activities/{id}`.
- Lists use `page` (1-based), `pageSize` (1-100), stable sorting and total count. Contacts support `search`, `customerId` and `isActive`. Activities support `search`, `kind`, `status`, `customerId`, `contactId` and `dueBefore` (inclusive). Both accept the existing `customField`/JSON-scalar `customValue` filter pair.
- POST accepts the module input DTO and returns 201 with Location. Full PUT accepts `{ "expectedVersion": 1, "values": { ...complete input... } }` and returns 200. DELETE requires `?expectedVersion=1` and returns 204. Unknown/foreign record IDs return 404; stale versions and referenced-record deletion conflicts return 409. Input errors return 400, unauthenticated access 401, missing permission 403.
- Responses include `version`, audit timestamps and redacted Custom Fields. Activity `completedAt` is server-owned. Input never controls IDs, TenantId, audit values or completion time.

## Contact basic details

`PUT /api/contacts/{id}/basic-details` requires `contacts.update`. The flat body requires `firstName`, `lastName`, `isActive` and a positive `expectedVersion`. Omitted or null `email`, `phone` and `jobTitle` clear those values. Reject unknown members with 400, including `customerId`, `customFields` (even null), `tenantId` and the full PUT wrapper. Apply the existing contact validation rules.

Lock the schema and tenant row in the full update order and verify the version under lock. Never assign the customer link or rewrite stored Custom Fields, including hidden and legacy values. No customer selection occurs, so this route requires no customer lookup grant. Return the existing redacted ContactResponse with the next version. Keep the audit and source Outbox in the same transaction. Reject unauthenticated or unauthorized edits with 401 or 403, missing or foreign records with 404 and stale edits with 409. A race with full PUT at the same version must commit exactly one update.

Discover `update-basic-details` in contact operation metadata. Never substitute full PUT. Its nested body, link authorization and writable-field replacement semantics remain unchanged.

## Domain and consistency

Contact and Activity are aggregate roots in separate pure Domain projects. Factories and private setters protect identifiers, text/contact validity, optional nonempty reference IDs, bounded JSON objects and status/timing rules. Atomic update methods validate before mutating; optimistic versions are concurrency tokens in addition to tenant predicates.

Activity status is `Planned`, `InProgress`, `Completed` or `Cancelled`. New activities start Planned or InProgress. Planned/InProgress can complete or cancel. Completed/Cancelled can only stay unchanged or reopen to Planned. Completing records UTC completion time; reopening clears it. End time requires a start and cannot precede it. Date/time input is normalized to UTC; past due dates are allowed.

Handlers coordinate module-owned transactions, current Custom Fields schema under shared advisory locks and row locks for update/delete. Domain has no Wolverine, HTTP, EF or FluentValidation references. Request shape/access uses existing Wolverine middleware; dynamic value validation runs under the transaction lock.

## Module collaboration, persistence and access

Use small public contract assemblies for tenant-filtered customer/contact existence lookups; implementations stay in their owning modules. Activities/Contacts do not reference other module implementations or domain entities. Assigning a customer link requires `customers.read`, assigning a contact link requires `contacts.read`, in addition to the current module operation permission. Missing/foreign links return a generic validation error without exposing foreign data.

Each module owns its DbContext, PostgreSQL schema, migrations/history, readiness check and `read/create/update/delete` permission catalog. Owner obtains registered permissions automatically. All records have tenant filters, nonempty-tenant constraints, alternate `(TenantId, Id)` keys and tenant concurrency predicates.

Composite foreign keys independently protect customer/contact links from concurrent deletion and cross-tenant assignment. Their referenced tables belong to other contexts; add the physical cross-schema constraints explicitly to the new module migrations without importing foreign EF entities. This deliberate schema coupling requires migration order: Directory, Customers, Metadata, Contacts, Activities. Deleting a referenced customer/contact returns 409; no cascade deletes CRM history. Deleting activities or removing their links permits later deletion of the referenced record.

## Acceptance and verification

1. Both modules are discovered and expose authorized CRUD and documented filters with PostgreSQL persistence.
2. Pure domain tests cover invalid contact data, atomic updates, optimistic versions, legal/illegal activity transitions and UTC/time ordering.
3. API tests verify successful flows, invalid input, every operation permission, foreign-tenant records, forged tenant/audit fields and cross-module link checks.
4. PostgreSQL tests independently reject cross-tenant inserts, detached spoofed writes and invalid composite references; existing delete handlers return 409 for referenced records.
5. Metadata/Custom Fields work for both entities: definitions, validation, redaction, protected-value preservation and filters. Direct Wolverine calls retain shared access/validation behavior.
6. Existing tests plus new module/architecture tests pass; build, migration SQL/model checks and documentation links pass. Extend dependency checks precisely for public contract assemblies while rejecting implementation/domain imports.
7. Update English README files, HTTP examples and applicable agent conventions. Apply only verified local development migrations; commit after validation, without pushing.

## Results

- Confirmed both modules were absent, then added Contacts and Activities with separate pure Domain projects, module-owned schemas/DbContexts/migrations, readiness checks, operation permissions, metadata, Custom Fields, filters and versioned CRUD through Wolverine.
- Added BCL-only customer/contact public lookup contract assemblies and implementations in their owners. Cross-module permission and existence checks do not import foreign implementations or domain entities. Architecture tests now precisely permit public contracts and verify their declared/compiled dependency boundaries.
- Added explicit tenant-aware cross-schema foreign keys to both initial migrations, without mapping foreign entities into either EF context. Reviewed generated SQL, including restrictive deletion, GIN indexes, nonempty-tenant/single-target/time-range constraints and module migration order.
- Full suite: **156 passed, 0 failed, 0 skipped**, in Debug and Release. New tests cover domain invariants, activity lifecycle/UTC, all CRUD permissions, version conflicts/concurrent edits, reference read permissions and tenant validation, database-level composite foreign keys, detached spoofed writes, forged server fields, Custom Fields redaction/preservation/filtering, direct Wolverine calls and deterministic schema-lock concurrency for both entities. All existing tests continue to pass.
- `dotnet build OpenNexusApi.slnx --configuration Release --no-restore`: passed with zero warnings and errors. All five `has-pending-model-changes` checks passed.
- Applied Contacts then Activities migrations to the verified local Compose PostgreSQL at `127.0.0.1:5433`; all three physical foreign keys exist. Existing customer row count was unchanged (the local Customers table was empty). Integration tests separately exercised populated customer/contact relationships and restrictive deletion.
- Updated both English README files, added `ContactsActivities.http` and aligned agent conventions and relevant English skills. All 15 skills pass the official validator; local links/code fences pass across 28 Markdown documents. Git whitespace validation passes with Windows line endings recognized.
- Scope remains API-only. Assignment, calendar integration, recurrence, reminders, notifications, attachments and durable external messaging are future work.

## Complete a task

POST `/api/activities/{id}/complete` accepts only `{"expectedVersion":1}` with a positive version. The existing `activities.update` check applies at HTTP and through Wolverine. Under the schema lock and tenant row lock, check the version before testing eligibility. Only a Task in Planned or InProgress can move to Completed. On success return 200 with the normal field-redacted Activity response. Stamp server UTC time, increment the version once and commit one Updated audit and source Outbox entry together. Keep content, scheduling, target and all Custom Fields intact. No target selection or related read grant is required. Full PUT remains unchanged.

Reject missing/invalid versions and extra JSON members (including nulls) with 400, missing authentication with 401, denied access with 403 and absent or foreign records with 404. Return 409 for a stale version, another kind or either terminal status. None of these attempts writes an update. Concurrent completions at one version must produce one success and one conflict. After a conflict or uncertain delivery, reload if authorized and check kind, status and version before deciding on another attempt. Never automatically resubmit with a newer version. An already completed task stays untouched even with its current version.

## Reopen a completed task

POST `/api/activities/{id}/reopen` accepts only `{"expectedVersion":2}` with a required positive version. Require `activities.update` at HTTP and on the scoped Wolverine command. Under the schema lock and tenant row lock, check the version first. Only a Completed Task may return to Planned. Clear `completedAt`, increment the version once and atomically commit the normal Updated audit and source Outbox entry. Return 200 with the normal redacted Activity. Preserve subject, description, schedule, target and all Custom Fields. No target selection or related read permission is required. Full PUT keeps its broader lifecycle rules.

Return 400 for invalid or missing versions and extra members even when null, 401 for missing authentication, 403 for denied access and 404 for missing or foreign records. Stale versions, other kinds and Planned, InProgress or Cancelled tasks return 409 without writes. Concurrent submissions at one version must produce one success and one conflict with no duplicate update.

UI guidance: offer Reopen only on a Completed Task with the reopen capability. Require an explicit user action and submit the displayed version once. On success use the returned record. On conflict or uncertain delivery reload if authorized, then require a fresh decision. Never retry automatically or fall back to full PUT.

## Global activity list by JSON

POST `/api/activities/search` is a read-only alternative to the global GET list. Send JSON such as `{"search":"follow up","page":1,"pageSize":20,"kind":"Task","status":"Planned","dueBefore":"2026-12-31T23:59:59Z"}`. All six members are optional. Use the existing `activities.read` policy, tenant scope and field redaction, including the same eligibility rules for API keys. This is independent of the human-only Customer/Contact name search.

Reuse ListActivitiesQuery. Trim search (maximum 200 characters before trimming), ignore blank text and match a literal case-sensitive substring in subject or description. Kind and status use exact enum names. The due cutoff is inclusive. Page defaults to 1 (1–1,000,000), pageSize to 20 (1–100). Return the same 200 page, total count and order as GET (due date with nulls last, creation time, ID). Do not change GET or add relationship or Custom Field filters to this body.

Send UTF-8 application/json to the fixed URL with no query string. Reject malformed bodies, duplicate or unknown members including nulls, query parameters and invalid filters with 400. The 2048-byte limit (413) fits 200 fully escaped UTF-16 units plus the other filters. Unsupported media returns 415. Authentication and permissions use the existing 401/403 responses. The handler marks responses no-store and never redirects. ListActivitiesQuery formats only its type name in Wolverine diagnostics, including validation failures. On synthetic data, compare both routes and verify tenant isolation, field redaction, OpenAPI and absence of markers in normal application request, SQL and error logs.

Clients must send the phrase only in the JSON body over HTTPS. Never fall back to GET with the phrase. A query string can be logged before rejection. Body capture by proxies, tracing, custom logging or sensitive SQL diagnostics is outside this guarantee and should stay disabled.

## Activity basic details

PUT `/api/activities/{id}/basic-details` requires `activities.update` at HTTP and through scoped Wolverine. Send exactly four members, for example `{"subject":"Follow up","description":null,"dueAt":"2026-12-31T15:00:00+02:00","expectedVersion":3}`. Require a nonblank subject up to 200 characters, a description up to 4000 characters or null, a due date/time or null and a positive version. Trim text and normalize dueAt to UTC as for full PUT. Explicit null clears description or dueAt. Missing members, invalid values and unknown members even when null return 400.

Like same-status edits on full PUT, this operation applies to every existing kind and status, including Completed and Cancelled. Keep kind, status, completedAt, start/end, target and all Custom Fields unchanged. No target selection or related read permission is needed. Discover `update-basic-details` via activity capabilities. Full PUT keeps its existing replacement and link checks.

Under the schema lock and tenant row lock, verify the supplied version, increment once and commit the edit with one Updated audit and source Outbox entry. Return 200 with the usual field-redacted Activity. Require 401 for missing authentication, 403 for denied access, 404 for absent or foreign records and 409 for stale versions. A concurrent completion and edit at one version have one winner. Errors must leave no partial writes. Reload after a conflict and require a new user decision. Never automatically retry or fall back to full PUT.
