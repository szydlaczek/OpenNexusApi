---
name: crm-create-spec
description: Prepare or refine an OpenNexus feature specification, contracts and acceptance criteria before implementation.
---

# Feature specifications

Read the [conventions](../../../api/AGENTS.md), user request and documents relevant to the affected area. Start with the [template](../../../api/specs/_template.md), omitting sections that do not apply.

- Save the document as `api/specs/<feature-name>.md`, or extend an existing specification for the same behavior.
- Define the owning module, inputs and outputs, business rules, access policies and tenant isolation. When changing existing behavior, describe compatibility with its consumers.
- Describe the domain context, aggregates, invariants and transaction boundary for rules spanning aggregates. Follow [crm-ddd](../crm-ddd/SKILL.md) and [crm-wolverine](../crm-wolverine/SKILL.md); commands/queries use inline typed invocations with authorization and FluentValidation middleware. Distinguish application responses from cascading messages and any separately requested durable transport.
- Inspect code before naming dependencies: Customers is the current reference; the frontend, search engine and workflows require separate foundations; audit and reliable events already have a [delivery foundation](../../../api/specs/audit-reliable-events.md). Distinguish requirements, assumptions and exclusions.
- Acceptance criteria describe outcomes observable by a user or API client. For tenant data access, include denial and isolation on writes as well as reads; specify how each criterion will be verified.
- Explain migrations and configuration when needed. Do not claim an integration or tests exist before they have been implemented.

Deliver the specification with material unresolved questions identified. A request to prepare a specification alone does not authorize implementation.
