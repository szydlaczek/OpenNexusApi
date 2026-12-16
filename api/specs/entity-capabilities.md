# Entity operations and capabilities (META-02)

Status: completed (2026-12-09).
Owner: Metadata; business modules own operation declarations and Domain lifecycle rules.

## Goal and scope

Expose actionable operation metadata for the six registered business entities: customers.customer, contacts.contact, activities.activity, sales.opportunity, sales.quote and sales.order. Describe real HTTP operations, current permission prerequisites, optimistic version inputs and status transitions. Directory and Sales pipelines are not registered entities and are not advertised by this feature.

This is entity-level discovery, not a record decision engine or authorization token. isGranted means all unconditional operation permissions are currently held; it does not promise that an arbitrary payload/record is valid. Conditional lookup/filter/reopen/conversion grants are reported separately. Execution continues to authorize and validate independently.

## Contracts

- GET /api/metadata/entities remains the existing list of readable entity summaries.
- GET /api/metadata/entities/{entityType} retains fields/schema/redacted Custom Fields and adds capabilityScope="entity" and operations.
- New GET /api/metadata/entities/{entityType}/operations returns {entityType,scope:"entity",operations}, without loading field definitions or business records.
- Operations use stable keys list/get/create/update/delete. Customers, Contacts and Activities also declare update-basic-details with body.expectedVersion and their respective update permissions. Activities declare read-only search (POST with activities.read and no version), complete and [reopen](contacts-activities.md#reopen-a-completed-task) (Completed to Planned only) with body.expectedVersion, activities.update and the task-only constraint. Sales also declares transition, and quotes declare convert. Each reports HTTP method/route, unconditional requiredPermissions, isGranted, expectedVersionLocation (body.expectedVersion or query.expectedVersion; null when unused), allowedRecordStatuses, initialStatuses, transitions, conditionalPermissions (condition code, required permissions and isGranted) and constraint codes.
- Conditional grants describe customer/contact/opportunity selection, contact filtering, opportunity reopening and new quote conversion; a false conditional grant does not deny an operation with that condition absent. Conversion replay retains its existing access rules.
- Readable entity definitions include supported operations with false grants where appropriate; unreadable entities are excluded from summaries and rejected with 403. Unknown types return 404. Missing identity/membership/tenant returns 401/403. No caller-supplied tenant or record selector is accepted.
- Metadata responses use Cache-Control: no-store; resolve database-backed access per request, never token permission claims or cross-request cache.

## Domain and application design

Each module explicitly registers its operation definitions alongside EntityMetadata in Platform.Core. No permission/route inference from entity names. Registry takes immutable deep snapshots and rejects duplicate operation keys, invalid method/version declarations and unknown permission names. No capability metadata enumerates hidden Custom Field names/values or records.

Keep lifecycle transition graphs and editable/initial states in pure Domain as immutable BCL/shared-kernel values, used both by aggregate behavior and module metadata projection. Preserve current transition semantics, date/reason/reference/converted-order checks and no-op activity edits; quote Accepted->Converted is advertised only by convert, never the generic status endpoint.

Metadata handlers use typed Wolverine queries and active membership before validation, then the entity read grant. The full response still uses the existing field schema/redaction. The dedicated operations endpoint needs no record or field-schema queries and causes no audit/source writes. Module execution boundaries and scoped security remain unchanged.

## State and validation semantics

Customers status changes use normal PUT, all valid statuses allowed. Activities also support [task completion](contacts-activities.md#complete-a-task) from Planned or InProgress. The full PUT remains available; new records start Planned/InProgress, terminal activities can reopen only to Planned (same-status content edits remain possible). Opportunities edit/delete only Open; close/reopen transitions preserve stage and Lost-reason rules. Quotes/orders edit/delete only Draft, with the converted-order deletion restriction retained; date checks constrain quote status changes. Version locations are mandatory on every existing mutation that requires them.

Constraint codes identify further server checks (custom-fields, references, quote-validity, lost-reason, selected-stage, conversion-history, conversion-replay); they contain no record-specific verdict. Clients must still handle 400/403/404/409 and reload stale versions.

## Acceptance and verification

| ID | Observable result | Verification |
| --- | --- | --- |
| AC-01 | Every registered entity declares its real operations, paths and version inputs; no fictitious endpoints | Registry/HTTP/OpenAPI contract tests |
| AC-02 | Reader/admin/Owner grants, conditional prerequisites and immediate revocation reflect current database roles with the same JWT | Signed-JWT API and direct Wolverine tests |
| AC-03 | Domain transition catalogs agree with actual transitions and record constraints remain enforced even when isGranted=true | Domain and execution tests, existing lifecycle regression |
| AC-04 | Foreign/unreadable entities, tenant field definitions and hidden field names/values do not leak through operations | Two-tenant/read-redaction/denial tests |
| AC-05 | Definitions are immutable, invalid registrations rejected, discovery adds no audit/events and uses no-store | Unit/API/persistence evidence checks |
| AC-06 | Release build/tests, seven EF checks, docs/examples/skills and roadmap match | Build/test/EF/Markdown/skill checks |

## Migration, configuration and compatibility

Additive JSON contracts and one read endpoint; existing business request formats, permissions and schema stay unchanged. No EF migration, data backfill, new infrastructure or configuration is expected. Verify all seven models. This does not implement Redis caching, custom workflows, per-record action decisions or frontend controls.

## Delivery results

- Delivered 34 operation declarations across all six registered entities, the dedicated operations query/endpoint and additive full-metadata capability fields. Definitions include real methods/routes, unconditional/conditional current grants, version locations, allowed/initial states, transitions and constraints. The registry deep-freezes nested definitions and rejects invalid registrations.
- Extracted immutable status graphs/editable states into pure Domain definitions consumed by aggregate behavior and metadata projection, preserving existing lifecycle/date/reason/conversion rules. Quote conversion remains separate from generic status changes. Entity-level isGranted flags never replace record or field checks.
- [Registry/domain tests](../tests/OpenNexusApi.Tests/Unit/EntityOperationTests.cs) verify immutability, bad registrations and actual transition behavior. [Signed-JWT API/security tests](../tests/OpenNexusApi.Tests/Integration/EntityCapabilitiesTests.cs) verify every declared route against real OpenAPI operations, reader/Owner grants, all conversion prerequisites, optional reference/filter permissions, closed-record and conversion-history enforcement, replay without new lookup grants, direct Wolverine authorization/validation, same-token revocation and no hidden/foreign field or record leakage. Read-only discovery creates no audit/source rows and successful responses use no-store.
- Focused capability suite: **58 passed** (35 registry/domain and 23 API cases). Initial registry/domain/Custom Fields regression: **72 passed**. Final `dotnet test OpenNexusApi.slnx -c Release`: **377 passed, 0 failed, 0 skipped**. `dotnet build OpenNexusApi.slnx -c Release --no-restore`: **0 warnings and 0 errors**.
- All seven `dotnet ef migrations has-pending-model-changes` checks passed. No migration or backfill was generated or applied; business schema and command formats are unchanged. All 16 project skills passed the official validator. README files, Metadata.http, relevant agent/CRUD/Sales guidance and roadmap were updated in English.
- Local Release smoke: live/ready/OpenAPI 200; anonymous operations discovery 401. OpenAPI exposes the new route, capability/conditional schemas and additive operations property. The temporary smoke process was stopped and its port released. Existing local PostgreSQL/Redis/RabbitMQ are healthy.
- Remaining scope exclusions are intentional: no record-specific capability endpoint, arbitrary workflow engine, Redis cache or frontend. The next recommended roadmap item is INT-01; no integration work was started.
