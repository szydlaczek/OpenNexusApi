---
name: crm-review
description: Review OpenNexus changes for requirement compliance, module boundaries, tenant isolation and concrete regressions.
---

# Change review

Read the [conventions](../../../api/AGENTS.md), task scope, specification and changed code with the context needed to assess it. A review-only request does not include fixes unless the user also asks for them.

- Compare the result with acceptance criteria, API consumer behavior and reported test results. Distinguish missing requested functionality from planned future features.
- Check platform/module dependency directions, `IModule` registration and contract boundaries. The existing project-reference test does not prove every boundary at the type or runtime level.
- Check Domain boundaries and aggregate rules according to [crm-ddd](../crm-ddd/SKILL.md). Moving code from an endpoint into a handler alone is insufficient: Domain protects invariants, while the handler supplies the transaction and current facts.
- Verify request access declarations and validators according to [crm-wolverine](../crm-wolverine/SKILL.md). Public business endpoints await typed `IMessageBus.InvokeAsync<TResponse>` calls, and handlers do not return HTTP IResult. Check discovery, authorization before validation, scoped lifetimes and direct bus calls. Review any new cascading messages, retries or automatic transactions for unintended execution or duplicate writes.
- Trace the tenant source through reads and writes, EF filters, concurrency tokens, DTOs, foreign keys and endpoint permissions. Include total counts, caches, search indexes and background jobs when changed.
- Review migrations, client compatibility, validation errors, pagination and possible data loss. Do not treat the `TenantId` concurrency token as protection against every editing conflict.
- For events and integrations, establish save/publication timing, failure effects, retries and restart behavior. Redis/RabbitMQ in Compose or a handler interface does not prove durable delivery.
- Assess tests by observable behavior and access-denial scenarios. Run relevant existing checks when the environment permits, and state their actual coverage.

Report confirmed issues in order of impact: location, concrete trigger, resulting behavior and proposed fix. Do not turn style preferences into functional defects. If no issues are found, say so explicitly and describe verification coverage and any material uncertainty.
