---
name: crm-create-search
description: Add OpenNexus search or indexing with an explicit provider contract, permission enforcement and tenant isolation in results.
---

# Search and indexing

Read the [conventions](../../../api/AGENTS.md), specification and [current platform plan](../../../api/specs/platform-foundation.md).

- Determine the required search mode: the existing Customers search filter matches name/email substrings in PostgreSQL. `ISearchProvider`, a search-definition registry, OpenSearch and vector search are not implemented yet.
- When extending a single list, stay within its slice and scope. Add a shared engine when the task requires one; separate the provider contract from its implementation and module search definitions.
- Define the index document, entity identifier, TenantId, allowed fields and required permissions. Do not index unnecessary sensitive data or the entire JSONB object under the assumption that all fields are public.
- Enforce tenant and permissions before pagination, counts, aggregations, suggestions and result snippets. Filtering a page already fetched from a global index does not provide isolation; obtain the tenant identifier from trusted context.
- For asynchronous indexing, describe updates, deletion, rebuilding and behavior when the provider is delayed or unavailable. Reliable indexing after data changes requires durable events/an Outbox.
- If a result links to a record, its API must verify access again. Search cache keys must include the tenant and permission context.

Test isolation between two tenants and users with different permissions, including total counts and suggestions. Verify document updates/deletion and failure behavior when a provider is part of the implementation. A SQL substring filter alone does not constitute full-text or vector search.
