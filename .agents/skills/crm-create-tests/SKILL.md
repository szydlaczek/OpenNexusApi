---
name: crm-create-tests
description: Add OpenNexus behavior and architecture tests, especially for APIs, migrations, permissions and tenant isolation on reads and writes.
---

# Feature tests

Read the [conventions](../../../api/AGENTS.md), specification and [ApiFixture](../../../api/tests/OpenNexusApi.Tests/Infrastructure/ApiFixture.cs). Choose tests according to the changed behavior and its risks.

- Tests live in `api/tests/OpenNexusApi.Tests`. Unit-test domain rules; test SQL, migrations, JSONB and persistence isolation on real PostgreSQL through Testcontainers.
- Aggregate factories and methods must protect rules without FluentValidation/HTTP. Follow [crm-wolverine](../crm-wolverine/SKILL.md) and test real `IMessageBus.InvokeAsync<TResponse>` calls: missing identity/permission and invalid input must prevent writes, with authorization preceding validation. Calling a handler directly does not demonstrate middleware behavior. Verify handler discovery across modules, scoped dependencies, cancellation and response handling where changed.
- The API fixture uses `WebApplicationFactory<Program>`, signed JWTs and temporary PostgreSQL and RabbitMQ containers. Apply Operations migrations before module migrations; native Wolverine storage must use the temporary database, never the local Compose database. Extend it with the new DbContext and migrations when adding a module. Do not use the local Compose database for automated tests.
- Verify acceptance criteria: successful outcomes, material errors, missing authentication and missing permission. For tenant-owned entities, use at least two tenants and check reads, lists and writes, including attempts to override TenantId in input.
- Persistence security changes require an attempted write with a detached entity using another tenant's record ID and the attacking tenant's TenantId, to verify the SQL predicate rather than only the read filter. Add foreign-key cases for new tenant-owned relationships.
- Do not replace real JWT validation with a test authorization bypass in security tests. Background work has no HttpContext; test its tenant scope separately when it is implemented.
- Architecture tests inspect ProjectReference and actual Domain/public contract assembly references. Domain permits only BCL and the shared kernel; module implementations may reference Platform, their own Domain and BCL-only `PublicContracts` projects. Preserve the prohibition on importing other module implementations or domains. Cross-context foreign keys maintained explicitly in migrations need PostgreSQL tests, not just model inspection.
- For audit/events, verify actor and tenant attribution, absence of protected field values, atomic rollback, append-only evidence, source relay concurrency/backoff, duplicate receipts, broker failure/recovery and authorized replay. Native error storage and tenant delivery states have different scopes; test the actual guarantee. Background handlers must work without HttpContext.
- Verify behavior rather than matching implementation code, method names or comment text. Documentation and skill changes require format/link checks, without artificial application tests.

Run from `api`:

```powershell
dotnet build OpenNexusApi.slnx
dotnet test OpenNexusApi.slnx
```

When working on one case, use `--filter` with its fully qualified test name. Report the checks actually run, their results and checks blocked by the environment; missing Docker does not constitute a passing integration test.
