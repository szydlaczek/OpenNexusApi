---
name: crm-create-integration
description: Add an OpenNexus module integration with an external service, webhook, cache or transport, including configuration and delivery reliability.
---

# Integrations

Read the [conventions](../../../api/AGENTS.md), integration specification and provider contract. Inspect the [delivery foundation](../../../api/specs/audit-reliable-events.md): Wolverine now uses PostgreSQL durable messaging and RabbitMQ. Redis is provisioned without application caching; specific external integrations still need implementation.

- Inbound machine access uses [tenant API keys](../../../api/specs/api-keys.md), not a new token issuer or a user JWT with forged grants. Keys belong to Directory, are sponsored by an active human membership and use the key/sponsor/eligible-grant intersection. Keep secrets in the caller's secret storage, send only the ApiKey Authorization header over HTTPS, and preserve one-time issuance, hash-only persistence and next-request rotation/revocation. Never log credentials/digests or copy them into event payloads. Outbound webhooks, general jobs and Redis caching remain separate roadmap work.
- Place the integration contract with its appropriate owner and put the provider implementation behind that contract. Register dependencies in the module or platform according to responsibility; keep domain logic independent of provider clients.
- Define the data scope, identifier mapping and trusted tenant source. Tenant-specific configuration and cache keys must be separated by TenantId; verify the mapping before trusting a tenant named in an external payload.
- Model configuration explicitly. Read secrets from environment configuration or user secrets; keep real keys out of examples, logs and events. Add package versions to `Directory.Packages.props`.
- Set HTTP timeouts and support cancellation. Retry only transient failures and operations safe to repeat; external writes require an idempotency key or another guarantee against duplicates.
- Verify webhook authenticity according to the provider contract, detect duplicates and check message freshness when the protocol defines it. Do not disable signature validation to simplify local testing.
- Distinguish successful local persistence from delivery to an external service. Use the existing transactional source Outbox and durable delivery; Queued only confirms native handoff. New subscribers need their own atomic receipt/effect and provider idempotency keys as described in [crm-create-subscriber](../crm-create-subscriber/SKILL.md).
- Use local stubs or suitable containers in tests. Operate on real systems only within the authorized task scope; an integration specification alone does not authorize sending data.

Verify the successful flow, timeouts, access denial, invalid input, retries and isolation of tenant configuration. Update setup instructions and local Compose only when the integration requires an environment change.
