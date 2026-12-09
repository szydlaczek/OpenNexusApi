# Opportunity contacts (SAL-02)

Status: completed (2026-12-09).
Owner: Sales; Contacts owns the public lookup contract and principal index.

## Goal, scope and decisions

Add one optional primary contact per opportunity. A contact may serve multiple opportunities, but must have a customer equal to the opportunity's customer in the same tenant. Choosing a contact therefore requires a customer; standalone contacts/opportunities remain supported without a link. Inactive contacts may be referenced for historical continuity, as in existing reference lookups.

Multiple participants, contact roles, contact details in Sales responses, automatic contact copying to quotes/orders and activity timelines are outside this scope. Existing opportunity lifecycle, money, Custom Fields, document compatibility, optimistic versions and atomic audit/source events remain unchanged.

## Contracts and compatibility

- OpportunityInput adds optional contactId (default null). POST and existing PUT {expectedVersion,values} retain their other fields; PUT replaces the selection and null/omission clears it. Add contactId to create/get/list/update/status responses.
- Selecting or retaining a non-null contact requires contacts.read in addition to the existing Sales, pipeline and customer lookup grants. Look up only through Contacts PublicContracts. Missing/foreign/unassigned/customer-mismatched contacts return a generic ContactId validation error (400), without contact names, email or foreign data. Empty IDs or contact without customer return 400.
- GET /api/sales/opportunities adds optional contactId equality filtering with normal pagination/counts. Using this filter requires contacts.read, including direct Wolverine calls; foreign/unknown IDs produce empty results, never cross-tenant data. Guid.Empty is invalid. No new permission name is needed.
- Sales read grants may return the stored contact identifier without expanding Contact data. Unfiltered reads and existing lifecycle operations do not require new lookup grants. Removing a link does not require contacts.read. All execution still authorizes current database-backed access independently.
- Stale edits remain 409, invalid field input 400, foreign opportunity IDs 404 and absent authentication/grants 401/403. No silent retries or version substitution are introduced.

## Domain, persistence and reliability

Opportunity stores a private-set nullable ContactId. Its factory/update methods validate IDs and require CustomerId when ContactId is selected before mutation; the application supplies current lookup facts. Append optional arguments so existing internal factory callers remain valid.

Contacts PublicContracts adds a small BCL-only reference projection containing ID/customer ID; existing ExistsAsync consumers remain compatible. Sales references that contract project only. No Sales dependency on Contacts entities, Domain or DbContext is introduced.

Contacts adds a unique non-partial index (TenantId,Id,CustomerId) while CustomerId remains nullable. Sales adds ContactId, a tenant/contact/customer index, a nonempty-contact check and a check requiring customer for a contact. An explicit composite FK (TenantId,ContactId,CustomerId) -> contacts.contacts(TenantId,Id,CustomerId), with restrictive update/delete behavior, independently enforces identity, tenant and customer matching. The non-null customer check prevents nullable composite FK bypass. The FK is maintained in the Sales migration, without mapping foreign entities into its EF model.

A referenced contact cannot be deleted or moved to another/no customer, even after the opportunity closes. Unlink or deliberately reopen/edit the opportunities first; no cascade or automatic rewriting occurs. Ordinary contact details/active state changes remain allowed. Database FK locking protects races where a contact is deleted/reassigned between lookup and Sales save. A losing mutation returns conflict and rolls back its business state, versions, audit and source events.

Keep schema and record locks, current field validation/redaction and SaveChanges transaction boundaries. Contact changes do not silently bump every linked opportunity version. No after-commit publisher, new event effects or infrastructure changes are needed.

## Acceptance and verification

| ID | Observable result | Verification |
| --- | --- | --- |
| AC-01 | Optional primary contact can be added/replaced/cleared; reads/status/list expose it and versions/lifecycle remain correct | Domain and signed-JWT API |
| AC-02 | Lookup/filter grants are enforced, including direct bus calls and authorization before validation; invalid/foreign/mismatched IDs do not write | API/Wolverine/security |
| AC-03 | Tenant/contact/customer consistency survives bypassed application checks, deletion/reparenting and races; null customer cannot bypass FK | Real PostgreSQL constraints/concurrency |
| AC-04 | Filters/counts and protected fields remain scoped; stale edits and failed reference changes add no audit/events | API/Custom Fields/audit regression |
| AC-05 | Existing data/version/timestamps/JSONB survive additive migrations; standalone contacts remain nullable | Populated migration and SQL review |
| AC-06 | Release build/tests and seven EF model checks pass; English docs/examples/instructions and roadmap agree | Build/test/EF/Markdown/skill checks |

## Migration and deployment

Generate new Contacts and Sales migrations; do not rewrite applied migrations. Apply Contacts before Sales in the normal Operations, Directory, Customers, Metadata, Contacts, Activities, Sales order. Roll back Sales's dependent FK before dropping Contacts's unique index. Existing opportunities receive null ContactId without a business edit/version increment/audit event. Existing contacts (including unassigned ones) remain unchanged. Review generated SQL and apply only to a verified local Compose development database. No new configuration is needed.

## Delivery results

- Delivered the nullable primary contact field throughout opportunity input/response/metadata/filtering, Contacts's BCL-only customer reference projection, Domain contact policy and existing middleware/lookup grants. Public-contract and pure Domain boundaries remain enforced by the architecture suite.
- [Domain tests](../tests/OpenNexusApi.Tests/Unit/OpportunityContactTests.cs) and [API/PostgreSQL tests](../tests/OpenNexusApi.Tests/Integration/OpportunityContactsTests.cs) cover selection/replacement/clearing, lifecycle/version atomicity, pagination, missing/foreign/customer-mismatched references, lookup/filter permission revocation, direct Wolverine authorization/validation, protected fields, document compatibility, detached spoofing, physical FK/check bypass attempts and concurrent saves. Contact deletion/reparenting is blocked for both open and closed opportunities; ordinary details/inactivation still work.
- The deterministic lookup/save race tests hold an uncommitted contact reassignment/deletion, wait until the Sales FK insert blocks, then commit the contact change. Sales returns 409 and leaves no opportunity/audit/source event. Concurrent opportunity edits with one version have one winner. Rejected reverse contact edits leave contact versions and evidence unchanged.
- Focused existing Sales/Contacts/architecture regression: **72 passed**. New focused suite: **40 passed** (9 domain, 31 API/PostgreSQL). Final `dotnet test OpenNexusApi.slnx -c Release`: **319 passed, 0 failed, 0 skipped**. `dotnet build OpenNexusApi.slnx -c Release --no-restore`: **0 warnings, 0 errors**. All seven EF model-consistency checks passed; all 16 project skills passed the official validator.
- Reviewed `20261209193446_ContactCustomerReferenceKey` and `20261209193450_OpportunityContacts` SQL. Populated migration tests preserve old identities, customer IDs, JSONB, timestamps and versions, keep unassigned Contacts nullable, and verify nine physical Sales FKs after upgrade and the original eight after ordered rollback. Neither migration backfills business audit or rewrites existing roots.
- Applied Contacts then Sales only to verified Compose PostgreSQL at `127.0.0.1:5433`, database `opennexus`. Local Customer/Contact/Opportunity counts stayed zero. Verified the physical tenant/contact/customer FK with ON UPDATE/DELETE RESTRICT and nullable Contacts.CustomerId/Opportunity.ContactId. Automated tests used isolated Testcontainers databases; no shared or remote database was migrated.
- Local Release smoke: live/ready/OpenAPI 200; anonymous opportunities 401. OpenAPI includes contactId in input/response and list parameters. The smoke process was stopped and its port released. PostgreSQL, Redis and RabbitMQ are healthy for local development.
- Updated English README files, Sales.http, agent conventions, Sales skill and roadmap. Multiple contact participants/roles, assignees and automatic copying to commercial documents remain outside this primary-contact scope. META-02 remains planned.
