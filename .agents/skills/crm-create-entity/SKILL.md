---
name: crm-create-entity
description: Add or change OpenNexus entities, relationships, EF Core mappings and PostgreSQL migrations while preserving tenant isolation.
---

# Entities and persistence

Read the [conventions](../../../api/AGENTS.md), specification and [CustomersDbContext](../../../api/src/Modules/Customers/Persistence/CustomersDbContext.cs).

- Place the entity in its owning module's separate Domain project, following [crm-ddd](../crm-ddd/SKILL.md). Tenant-owned entities inherit from `OpenNexus.Platform.Domain.TenantEntity`; their context, outside Domain, inherits from `TenantDbContext`. Explicitly justify a different access model for global data.
- Factories receive the tenant from trusted application context. Identifiers, audit fields, system flags and child collections have no public setters. FluentValidation request checks do not replace aggregate invariants.
- Configure the entity with a `TenantId == CurrentTenantId` query filter, `TenantId` as a concurrency token, a `(TenantId, Id)` alternate key and a constraint rejecting an empty tenant. The base class alone does not configure the module's filter or EF metadata.
- Link tenant-owned database relationships through `(TenantId, Id)` so foreign keys cannot connect data from different tenants. Do not introduce EF navigation properties to entities from another module's implementation.
- For cross-context scalar references, follow [Contacts and Activities](../../../api/specs/contacts-activities.md): validate through public lookup contracts and maintain composite foreign keys explicitly in the owning migration without importing foreign EF entities. Review these physical constraints when changing migrations; model snapshots alone do not describe them. Apply referenced module migrations first and test database rejection independently of application checks.
- Choose required fields, lengths, PostgreSQL types and indexes to match operations. Store dynamic data in `jsonb`; the current pattern uses `JsonDocument`. For entities supporting Custom Fields, register `EntityMetadata` and use the existing `ICustomFieldService` according to the [metadata specification](../../../api/specs/metadata-custom-fields.md). JSONB without validation and response redaction does not provide field definitions or field access control.
- Preserve IAuditActor constructor injection and base.OnModelCreating in module contexts. SaveChanges must atomically generate append-only audit and source events; shared tables are excluded from module migrations and owned by OperationsDbContext. Apply Operations first. Global entities require explicit owning-context audit attribution. Raw SQL/bulk writes bypass automatic audit and need an explicit design and tests. See [audit and reliable events](../../../api/specs/audit-reliable-events.md).
- Resolve the tenant in the application and pass it to the factory; persistence sets audit values through EF metadata. DTOs do not bind entities. Map private fields and enums while preserving existing columns. Do not bypass `SaveChanges` with raw SQL or `ExecuteUpdate`/`ExecuteDelete` without separate protection and isolation tests.

Generate migrations with EF CLI from `api`, specifying the module project, host startup project and correct DbContext. Review generated SQL, data-loss risks and snapshot consistency. For a new context, configure a separate migration-history schema. Generating an entity does not authorize automatically applying migrations to a shared or production database.

Verify persistence on PostgreSQL: writes and reads, relationships across tenants, detached-entity spoofing attempts and migration application. The `TenantId` concurrency token protects against writes to another tenant; it does not version edits by users within the same tenant.
