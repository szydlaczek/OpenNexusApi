---
name: crm-create-workflow
description: Implement an OpenNexus business process or workflow with explicit state transitions, authorization and durable effects appropriate to its requirements.
---

# Business processes and workflows

Read the [conventions](../../../api/AGENTS.md) and process specification. A shared workflow engine is not yet part of the platform.

- Describe states, allowed transitions, conditions, actors and permissions for each transition. Distinguish a workflow within one module from the need for a shared configurable process engine.
- Keep transition logic with the process owner; do not scatter rules across UI, controllers in other modules and subscribers. Do not permit arbitrary state assignment through a general DTO when that would bypass process rules.
- Atomically save state, task-required history and durable business-effect requests when the rules require it. For effects outside the transaction, use Outbox/idempotency or explicitly describe and handle partial failure.
- Account for concurrent transition attempts. The current TenantId concurrency token does not prevent conflicts between users of the same tenant; add versioning or a state predicate separately where required.
- Process data, timers and relationships belong to one tenant. Background jobs require a tenant scope independent of HttpContext and durable scheduling when they must survive restarts.
- Repeated commands, redelivered events and process restarts must not cause unintended duplicate effects.

Derive tests from the transition table: successful path, illegal state, missing permission, another tenant, concurrent execution and retries where applicable. Do not implicitly expand a single status change into an editor or general workflow engine.
