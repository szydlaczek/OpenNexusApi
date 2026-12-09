---
name: crm-create-crud
description: Implement or extend OpenNexus CRUD endpoints using Minimal API and vertical slices with DTOs, validation and authorization.
---

# CRUD endpoints

Read the [conventions](../../../api/AGENTS.md), feature specification and [reference customer creation slice](../../../api/src/Modules/Customers/Features/CreateCustomer/CreateCustomerEndpoint.cs).

- Give each operation a slice in `Features/<Operation>`, mapped by its owning module. Follow [crm-ddd](../crm-ddd/SKILL.md) and [crm-wolverine](../crm-wolverine/SKILL.md): the endpoint awaits `IMessageBus.InvokeAsync<TResponse>`, the handler coordinates the operation, and the aggregate protects domain rules. Preserve the exact response type and map it to HTTP in the endpoint.
- Use input and output DTOs in `Contracts`; do not bind EF entities. Keep `TenantId`, audit timestamps and server-owned fields out of input DTOs.
- Register command and query validators for the shared Wolverine middleware, for example `AddInputValidation<TCommand,TInput>()` and `PagedRequestValidator<T>` for lists. Authorization runs before sequential FluentValidation; validation exceptions map to ValidationProblem at the HTTP boundary. Do not reintroduce endpoint validation filters. Customers `PUT` replaces active writable Custom Fields while preserving protected, archived and historical unknown values according to the [metadata specification](../../../api/specs/metadata-custom-fields.md). Validate values against the current schema under a transaction lock; redact fields according to access permissions in every response, including write results and lists.
- Map explicit permissions for each operation. All reads and writes go through the tenant DbContext; a record missing from the current tenant returns 404 even when its ID exists in another tenant.
- For registered entities, maintain explicit [operation metadata](../../../api/specs/entity-capabilities.md) alongside the module's EntityMetadata: actual routes/methods, unconditional and conditional permissions, version locations and lifecycle constraints. EntityOperationDefinitions.Crud supplies declarations only, never execution or inferred grants. Keep transitions shared with Domain behavior. isGranted is a current entity-level prerequisite; it must not replace command authorization, record checks or Custom Field grants, and discovery must not expose hidden fields/records.
- Lists have validated pagination, a page-size limit and stable ordering. Apply the same tenant restriction to filters and total counts; map requested sorting to allowed fields.
- Creation returns 201 with `Location`, reads/updates return 200, and successful deletion returns 204. Document additional domain failures in the specification and OpenAPI according to actual behavior.
- Pass `CancellationToken` to queries and writes. Preserve the [transactional audit/source Outbox](../../../api/specs/audit-reliable-events.md) in TenantDbContext.SaveChanges. Do not publish after commit; Queued only confirms native handoff, and external effects need idempotent subscribers.

Update the `.http` request file and API tests. Verify validation, list limits, 401/403 responses, protection against tenant overrides, and read/update/delete attempts against another tenant's record.
