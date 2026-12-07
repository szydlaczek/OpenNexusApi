---
name: crm-create-subscriber
description: Add an OpenNexus event subscriber with the correct DI scope, tenant context and delivery guarantees for its business effects.
---

# Event subscribers

Read the [conventions](../../../api/AGENTS.md), event contract and [InProcessEventBus](../../../api/src/Platform/OpenNexus.Platform.Events/InProcessEventBus.cs).

Wolverine currently dispatches application commands/queries, as described in [crm-wolverine](../crm-wolverine/SKILL.md). The `IEventBus` below remains separate; adopting Wolverine does not itself migrate event subscribers or enable durable transport. Change that boundary only when the task requests event integration.

- The published contract belongs to the event owner's public `Contracts`; extract it into a separate assembly when another module needs to consume it. Do not reference the publishing module's implementation.
- Implement `IEventHandler<TEvent>.HandleAsync(TEvent, CancellationToken)` in `Subscribers`, and register `AddScoped<IEventHandler<TEvent>, ...>` in the module.
- The current bus executes handlers sequentially in the request scope, and an exception stops further delivery. It has no persistence, retries, deduplication or delivery guarantee; publishing after `SaveChanges` does not roll back the save when a handler fails.
- In an HTTP scope, the event tenant must match the operation tenant. A future background consumer has neither a signed user nor a working `HttpTenantContext`: provide an explicit trusted tenant scope for the consumer. Do not use a global mutable tenant or bypass query filters.
- For payments, orders, notifications requiring delivery guarantees or external calls, implement Transactional Outbox and idempotency before treating delivery as reliable. A RabbitMQ container alone does not provide transport integration.
- Keep secrets and entire entities containing personal data out of events when identifiers and the necessary values are sufficient.

Test the handler's observable effect, correct tenant and failure behavior. For durable transport, also test duplicates and redelivery.
