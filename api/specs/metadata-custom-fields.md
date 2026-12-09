# Entity metadata and Custom Fields

Status: completed
Follow-up: [META-02](entity-capabilities.md) adds explicit operations, current permission capabilities and Domain-backed status metadata to registered entity discovery. Original implementation results below remain historical.
Current execution: commands/queries now use [Wolverine](wolverine-refactor.md). The original results below record the earlier Mediator-based implementation; field, access and transaction behavior is preserved.
Owner: Metadata bounded context; Customers integration through Platform.Core contracts.

## Goal and scope

Provide API metadata for future dynamic forms and tenant-specific custom field definitions backed by PostgreSQL. The first registered entity is `customers.customer`. This implements the metadata/Custom Fields stage requested by the user, using the existing JSONB storage and DDD/Mediator conventions.

Assumptions: code registers supported entities and built-in fields; tenants configure additional fields without schema migrations. There is no frontend, arbitrary entity creation, calculated fields, defaults, uniqueness, custom scripts or cross-module search in this stage. Filtering initially supports one scalar equality condition; range queries and custom sorting remain future work.

## Contracts

- GET `/api/metadata/entities`: entities readable by the current member.
- GET `/api/metadata/entities/{entityType}`: built-in fields, active custom fields readable by the caller, per-field write capability, and whether a tenant schema has been configured.
- GET `/api/custom-field-definitions?entityType=customers.customer&page=1&pageSize=20&includeArchived=false` and GET `/{id}`: administrative definition reads.
- POST `/api/custom-field-definitions`: create definition (201).
- PUT `/api/custom-field-definitions/{id}`: edit presentation, validation, access and active state, requiring `expectedVersion` (409 on stale version).
- DELETE `/api/custom-field-definitions/{id}?expectedVersion=1`: archive definition; retain stored values and its reserved key.
- Existing Customers endpoints validate writes, redact restricted custom values in all responses and preserve values the caller cannot edit. GET Customers additionally accepts `customField` and `customValue` (a JSON scalar) for equality filtering on an active readable definition.

Types: `Text`, `Integer`, `Decimal`, `Boolean`, `Date` (strict ISO yyyy-MM-dd), `Select`, `MultiSelect`. Definitions contain immutable entity/key/type, label, description, required flag, display order, optional maximum text length/numeric limits, choices, optional registered read/write permission names, active state and version. Keys are lowercase snake_case (1-64 characters), cannot collide with built-in fields and are unique per tenant/entity including archived definitions. At most 100 definitions per entity; choices are distinct and bounded. Duplicate JSON object keys are rejected.

## Domain, transactions and access

Metadata owns CustomFieldDefinition aggregate and pure value validation in a separate Domain project. Shared registry/contracts are in Platform.Core; module implementations never reference each other. Mediator authorization and FluentValidation run before handlers. Domain rules also work independently.

Administrative operations require `metadata.fields.read/create/update/delete` respectively. Assignment of a field permission requires that it exists and is already held by the actor. Form metadata requires the registered entity read permission. Custom field write access requires its read and write permissions, in addition to the Customers operation permission. Hidden values are redacted on create/update/get/list and retained on update. Supplying a restricted field is denied (403); a required field inaccessible during creation also prevents creation. Filters require read access and cannot disclose hidden values through counts.

Definitions use metadata schema, tenant filters, nonempty-tenant constraint, unique `(TenantId, EntityType, Key)` and tenant concurrency predicates; version protects concurrent definition edits. Definition mutations take an exclusive transaction advisory lock per tenant/entity. Customers writes take the corresponding shared lock through commit, then load current definitions. This prevents a schema mutation between value validation and commit without cross-module DbContext references.

## Compatibility and lifecycle

An entity with no definition history remains in legacy JSON-object mode, retaining the existing 16384-character limit. Once any definition exists, new/changed unknown keys are rejected. Existing unknown values may be retained unchanged and are preserved when omitted. This permits adoption without silently deleting historical JSON. Archived fields reject new/changed values and retain existing values; archiving never falls back to legacy mode. Writable active fields retain existing PUT replacement semantics (omission clears them). Hidden/non-writable fields are preserved. Required/type/choice changes validate future writes; existing records are not rewritten or backfilled. Changing key or type requires a new definition and an explicit later data migration.

## Persistence and deployment

Generate the initial Metadata migration and add a GIN index to Customers.CustomFields for scalar containment queries. Apply all module migrations explicitly. Readiness includes Metadata. No new external dependency or automatic startup migration is needed. Tests use disposable PostgreSQL, never the local Compose database.

## Acceptance and verification

1. Registered entity metadata is permission-filtered and includes accurate built-in/custom field types and edit capability.
2. Definition CRUD validates configuration, reserves keys, enforces versions and tenant isolation, including detached writes.
3. Every supported value type, required/missing/null/range/choice behavior and duplicate keys are validated without database dependencies.
4. Customer writes and direct mediator calls reject invalid values without changing stored data; legacy adoption retains existing values.
5. Field permissions redact every response, preserve protected values and deny unauthorized edits/filtering.
6. Scalar filters execute in PostgreSQL with tenant isolation and accurate counts; schema/write locks serialize incompatible concurrent changes.
7. All existing tests, new focused tests, build, model consistency, migration SQL review and documentation link checks pass. Both README files remain English and include configuration/API examples and limitations.

## Results

- Implemented the Metadata bounded context and pure Domain project, registry/contracts in Platform.Core, tenant definition persistence, mediator requests/handlers and thin endpoints. Customers references no Metadata implementation or Domain types.
- Added all seven value types and configuration invariants, per-field access enforcement and redaction, versioned updates, archival/restoration, bounded definition history, legacy adoption and scalar equality filters.
- Added a Metadata migration and a Customers GIN-index migration; reviewed their generated SQL. All three EF model-consistency checks pass.
- `dotnet build OpenNexusApi.slnx --no-restore`: passed with zero warnings and errors.
- Full suite: **113 passed, 0 failed, 0 skipped**. Includes domain value/configuration tests, definition lifecycle/version/tenant tests, direct mediator validation, every scalar filter type on PostgreSQL, field access/read-only preservation and two deterministic advisory-lock concurrency scenarios. Existing Directory/Customers/security tests continue to pass.
- Applied both new migrations to the verified local Compose PostgreSQL at `127.0.0.1:5433`. Customer row count was unchanged (the local Customers table was empty); the GIN index exists. PostgreSQL integration tests independently verify populated legacy JSON survives adoption and archival.
- Updated both English README files, added `Metadata.http`, and aligned agent instructions and relevant project skills. Official validation passes for all 14 skills; local links/code fences pass across 25 Markdown documents. Git whitespace validation passes with Windows line endings recognized.
- Remaining limitations are the scoped exclusions above: no frontend, defaults/computed/unique fields, multi-condition/range/array filtering, custom sorting or cross-module search. Required/choice changes validate future writes without automatic data backfill. Legacy mode intentionally remains permissive until the first definition is configured.
