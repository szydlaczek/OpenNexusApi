# OpenNexusApi backend

A .NET 10 modular CRM API using ASP.NET Core Minimal API, DDD, vertical slices, EF Core and PostgreSQL.

For a feature overview, see the [repository README](../README.md). This guide covers architecture, local setup, access administration and development.

Read and maintain the shared [development roadmap](../ROADMAP.md) for current status, priorities and remaining work. Detailed feature contracts stay in specs.

Use [GEN-01](specs/module-template.md) to try `crm-module`, `crm-read`, `crm-command` and `crm-metadata` in isolation. Use [crm-read --guarded](specs/module-template.md#guarded-read) to declare a human-only operation permission. All generated handlers deny access. [crm-read-test](specs/module-template.md#read-denial-test-starter) generates one xUnit test for an existing read starter. The templates leave the host and solution untouched.

## Application and domain boundaries

- **Customers** owns customer records and their business rules.
- **Contacts** owns people and optional customer links; **Activities** owns tasks, notes, calls, meetings and optional customer/contact targets.
- **Sales** owns pipelines/stages, opportunities, quotes and orders, their pricing arithmetic, lifecycle and conversion.
- **Integrations** owns outbound webhook subscriptions, encrypted signing keys and durable delivery/attempt history. It consumes canonical platform events without importing other module implementations.
- **Directory** owns tenants, user profiles, memberships, roles, integration API keys and access administration.
- **Metadata** owns tenant custom field definitions and exposes registered entity metadata. Customers consumes `ICustomFieldService` from Platform.Core without referencing the Metadata implementation.
- Each module has a separate Domain project referencing only `OpenNexus.Platform.Domain` and BCL.
- Aggregate roots use factories, private setters and intention-revealing methods. MembershipRole is a child of Membership; external user identity is a value object.
- Domain policies enforce tenant-bound grants, Owner protection and legal state changes independently of HTTP validation.
- `Features` contains typed commands/queries, application handlers and thin HTTP adapters.
- Wolverine discovers public convention-based handlers in the host and registered module assemblies. Endpoints await `IMessageBus.InvokeAsync<TResponse>` with explicit response types.
- `OpenNexus.Platform.Application` defines access-controlled request records and shared Wolverine middleware. It authorizes first, then runs FluentValidation validators sequentially in the message scope.
- Module-owned DbContexts act as units of work. EF mapping and migrations stay outside Domain.
- Small BCL-only `PublicContracts` assemblies expose customer/contact existence lookups. Modules never import another module's implementation or Domain. Cross-context relational foreign keys are explicitly owned by the new module migrations.

The request flow is:

```text
Endpoint -> IMessageBus.InvokeAsync<TResponse>(command/query)
         -> ApplicationRequestMiddleware: authorization
         -> ApplicationRequestMiddleware: sequential FluentValidation
         -> Application handler
         -> Aggregate behavior / domain policy
         -> Module persistence
```

HTTP policies remain in place. Direct Wolverine calls also require an authenticated identity and the request's declared membership/permission policy, and run their validators before the handler. Background callers must provide a trusted current-user/tenant scope; they do not receive an anonymous bypass.

The host configures Wolverine after module registration and pins its application assembly. `ApplicationRequestPolicy` applies closed generic middleware to each application message and rejects discovered OpenNexus messages without an access declaration. EF contexts/options, current-user/access services, registered validator collections and IAuditActor use their actual scoped DI registrations through explicit `AlwaysUseServiceLocationFor` entries; the global service-location policy remains restrictive.

The host references `WolverineFx.RuntimeCompilation` for generated handler/middleware execution. HTTP commands execute inline with explicit business transactions and locks. Reliable notifications use a transactional source Outbox and PostgreSQL-backed Wolverine durable inbox/outbox over RabbitMQ. Automatic EF transactional middleware remains disabled. See [request execution](specs/wolverine-refactor.md) and [reliable delivery](specs/audit-reliable-events.md).

Validation failures map to HTTP 400 validation Problem Details. Typed domain failures map to 400, 403 or 409 depending on their meaning. Handler results contain DTOs or operation outcomes, not HTTP objects.

## Local setup

Requirements:

- A .NET 10 SDK matching [global.json](global.json).
- Docker Desktop configured for Linux containers.

Run all commands below from the `api` directory in PowerShell.

### Visual Studio

Open [OpenNexusApi.slnx](OpenNexusApi.slnx), set `OpenNexusApi` as the startup project, select **http** and press **F5**.

This profile enables `LocalInfrastructure__Enabled=true`. Before API startup, the host runs Docker Compose for PostgreSQL, Redis and RabbitMQ and waits for healthy containers. A dependency startup failure prevents API startup.

On Windows, the host attempts to start Docker Desktop from the default installation directory if the engine is unavailable, waiting up to three minutes. Initial image downloads can take several minutes. Opening Visual Studio or the solution alone does not start containers.

The **http (bez Dockera)** profile runs only the API. Builds and tests do not activate the profile's infrastructure bootstrap. The bootstrap is restricted to Development.

| Service | Address | Development credentials |
| --- | --- | --- |
| PostgreSQL | `localhost:5433`, database `opennexus` | `opennexus` / `opennexus_local_only` |
| Redis | `localhost:6379` | No password in local Compose |
| RabbitMQ AMQP | `localhost:5673` | `opennexus` / `opennexus_local_only` |
| RabbitMQ management | `http://localhost:15673` | Same as AMQP |

Ports bind to `127.0.0.1`. PostgreSQL and RabbitMQ use alternate host ports to coexist with other local installations. All services have persistent volumes and health checks.

### Database migrations and terminal startup

```powershell
docker compose up -d --wait
dotnet restore
dotnet tool restore
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet ef database update --project src/Platform/OpenNexus.Platform.Persistence --startup-project src/Host/OpenNexusApi --context OperationsDbContext
dotnet ef database update --project src/Modules/Directory --startup-project src/Host/OpenNexusApi --context DirectoryDbContext
dotnet ef database update --project src/Modules/Customers --startup-project src/Host/OpenNexusApi --context CustomersDbContext
dotnet ef database update --project src/Modules/Metadata --startup-project src/Host/OpenNexusApi --context MetadataDbContext
dotnet ef database update --project src/Modules/Contacts --startup-project src/Host/OpenNexusApi --context ContactsDbContext
dotnet ef database update --project src/Modules/Activities --startup-project src/Host/OpenNexusApi --context ActivitiesDbContext
dotnet ef database update --project src/Modules/Sales --startup-project src/Host/OpenNexusApi --context SalesDbContext

dotnet ef database update --project src/Modules/Integrations --startup-project src/Host/OpenNexusApi --context IntegrationsDbContext
dotnet run --project src/Host/OpenNexusApi --launch-profile http
```

Migrations are explicit; the host does not apply them automatically. Apply Operations first, then all seven module contexts in the order above. Contacts depends on Customers; Activities depends on Customers and Contacts; Sales depends on Customers. Apply Integrations last, after Operations/Directory and existing modules; it adds restricted tenant/source references. Roll it back before its principals. Sales must be rolled back before Customers/Contacts. Reverse that dependency order when rolling these module migrations back. The new migrations add `contacts.contacts`, `activities.activities`, indexes and tenant-aware foreign keys without rewriting existing customer data. Cross-context foreign keys are deliberately maintained in module migrations rather than importing foreign EF entity mappings.

### Browse the API

After running `dotnet run --project src/Host/OpenNexusApi --launch-profile http` from `api/`, open [Swagger UI](http://localhost:5080/swagger) manually. Both Development profiles serve the same local viewer. Filter by tag and expand operations to inspect the existing OpenAPI document. The viewer has no sign-in or request submission controls. Use an authenticated client for protected operations. Outside Development, neither documentation route is registered.

- API: `http://localhost:5080`
- OpenAPI JSON in Development: `http://localhost:5080/openapi/v1.json`
- Liveness: `/health/live`
- Readiness: `/health/ready`, checking connectivity and pending migrations for Operations and all seven module contexts.

Stopping debugging leaves containers available for the next run. Use `docker compose stop` to stop dependencies, or `docker compose down` to remove containers/network while keeping named volumes.

### Configuration overrides

Compose and `appsettings.Development.json` contain matching local PostgreSQL, Redis and RabbitMQ settings. RabbitMQ carries durable change notifications through Wolverine. Redis remains provisioned; application caching is not implemented.

Optionally copy `.env.example` to `.env` to change container settings. A Compose `.env` file does not configure the .NET process. Update the corresponding .NET settings as well:

- `ConnectionStrings__Postgres`
- `ConnectionStrings__Redis`
- `ConnectionStrings__RabbitMq` (AMQP URI; encode special characters in credentials)

For example:

```powershell
dotnet user-secrets set 'ConnectionStrings:Postgres' 'Host=localhost;Port=5433;Database=opennexus;Username=opennexus;Password=your-password' --project src/Host/OpenNexusApi
```

## First administrator and tenant

By default, no identity may provision tenants. Configure the exact issuer/subject pair of the first administrator in user secrets. The following values match a local token created with `dotnet user-jwts --name developer`:

```powershell
dotnet user-secrets set 'Directory:ProvisioningAdministrators:0:Issuer' 'dotnet-user-jwts' --project src/Host/OpenNexusApi
dotnet user-secrets set 'Directory:ProvisioningAdministrators:0:Subject' 'developer' --project src/Host/OpenNexusApi
dotnet user-jwts create --project src/Host/OpenNexusApi --name developer --audience http://localhost:5080 --valid-for 1h --claim 'tenant_id=11111111-1111-1111-1111-111111111111'
```

The token tool updates Development bearer configuration and stores signing material in user secrets. Restart the API after configuring these settings. Keep tokens and real secrets out of version control.

Copy the generated token into the variable below or into [Directory.http](src/Host/OpenNexusApi/Directory.http):

```powershell
$token = 'paste-token-here'
$headers = @{ Authorization = "Bearer $token" }
Invoke-RestMethod 'http://localhost:5080/api/tenants' -Method Post -Headers $headers -ContentType 'application/json' -Body '{"id":"11111111-1111-1111-1111-111111111111","name":"Example company"}'
Invoke-RestMethod 'http://localhost:5080/api/me' -Headers $headers
Invoke-RestMethod 'http://localhost:5080/api/customers' -Method Post -Headers $headers -ContentType 'application/json' -Body '{"name":"Acme Ltd","email":"office@acme.com","customFields":{"nip":"1234567890"}}'
Invoke-RestMethod 'http://localhost:5080/api/customers?page=1&pageSize=20' -Headers $headers
```

Create each tenant once; repeating its ID returns 409. Provisioning atomically creates the tenant, creator profile if necessary, system Owner role and active Owner membership.

The optional tenant ID supports existing local customer data under the same TenantId. If omitted, the server generates an ID; subsequent access tokens must contain that ID.

A configured provisioning administrator may create and restore tenants. This configuration does not automatically grant access to data in tenants where that identity has no membership.

## API keys

Use API keys for machine integrations and JWTs for human administration. HTTPS is required in deployment. Send credentials only as `Authorization: ApiKey <credential>`; query strings, `X-API-Key`, payload tenant IDs and mixed Bearer/ApiKey credentials are unsupported. JWT validation and issuer/audience/signature configuration remain unchanged.

An active human member needs `directory.api-keys.read` to list/read keys and eligible grants, or `directory.api-keys.manage` to create/update/rotate/revoke them. Owner receives both automatically; existing custom roles need explicit grants. The actor must also hold every existing/requested configured business permission when managing a key. Administration rechecks current grants under the tenant transaction lock.

| Method | Path | Input / result |
| --- | --- | --- |
| GET | `/api/api-keys?page=1&pageSize=20` | Paged safe metadata; pageSize 1–100 |
| GET | `/api/api-keys/{id}` | Safe metadata, including versions, sponsor, expiry and revocation |
| GET | `/api/api-keys/permissions` | Eligible permissions intersected with the human caller's current grants |
| POST | `/api/api-keys` | `{name,permissions,expiresAt}` → 201 `{key,credential}` |
| PUT | `/api/api-keys/{id}` | `{name,permissions,expectedVersion}` → metadata; expiry unchanged |
| POST | `/api/api-keys/{id}/rotate` | `{expiresAt,expectedVersion}` → `{key,credential}` |
| POST | `/api/api-keys/{id}/revoke` | `{expectedVersion}` → metadata; terminal revocation |

Create example (use a future UTC date, at most 365 days away):

```http
POST /api/api-keys
Authorization: Bearer <human-jwt>
Content-Type: application/json

{"name":"ERP customer sync","permissions":["customers.read","customers.create"],"expiresAt":"<future UTC timestamp>"}
```

Replace the timestamp placeholder before sending. All key-management responses use `Cache-Control: no-store`. Save `credential` immediately in the integration's secret storage. It appears only after successful creation/rotation; GET/list/update/revoke never return it or its digest. The format is `onx_<key ID in 32 hex characters>.<43-character random secret>`. Secrets have 256 bits of randomness; PostgreSQL stores only the SHA-256 digest of the complete credential and authentication compares digests in constant time.

Every key has an immutable issuing membership (its sponsor). Effective access is the intersection of the key's configured permissions, the sponsor's **current** database grants and the explicitly API-key-eligible catalog. Customers, Contacts, Activities, Sales and Custom Field administration are eligible; Directory/Operations administration and new permissions are ineligible by default. Metadata discovery and protected field rules use the same bounded access. Configured scopes in metadata are a ceiling, not a list of currently effective grants. A key sponsored by an Owner remains a non-Owner service identity.

Keys cannot use `/api/me`, tenant enumeration/provisioning, personal audit or key administration. There is no separate human profile or sign-in for a key. Business audit uses issuer `urn:opennexus:api-key` and subject equal to its stable key ID in N format. Audit/source events contain metadata/property names, never credential or digest values. Authentication performs no usage/audit writes.

Versions start at 1. Update/revoke increment `version`; rotation also increments `credentialVersion` and replaces the secret immediately while preserving the key ID, sponsor and scopes. Read the current version before each mutation. Stale versions return 409, absent/invalid versions return 400, foreign/unknown IDs return 404. Revoked keys cannot be edited or renewed; expired non-revoked keys may be rotated by an authorized human. There is no delete/restore or sponsor-transfer endpoint.

Invalid, expired, revoked or inactive-sponsor/tenant credentials return generic 401; valid keys lacking a current operation grant return 403. Rotation, revocation and sponsor/role/tenant access changes apply on the next request with the same credential. In-flight business requests retain their scoped access snapshot, as with JWTs. A sponsor may temporarily lose a grant and later regain it, restoring that configured key scope unless the key is revoked.

Apply Directory migration `20261209210615_TenantApiKeys` using the existing migration order. It adds `directory.api_keys` with tenant/version concurrency protection, positive versions and a restrictive tenant/sponsor composite FK; it does not rewrite existing memberships. No seed credentials, extra containers, credential cache or authentication provider settings are required.

See [ApiKeys.http](src/Host/OpenNexusApi/ApiKeys.http), the [specification](specs/api-keys.md) and [roadmap](../ROADMAP.md). Webhooks, general jobs, broader search and application Redis caching remain separate items.

## Outbound webhooks

Human administrators configure outbound notifications using `integrations.webhooks.read` and `integrations.webhooks.manage`. These permissions are API-key ineligible; Owner receives them automatically, custom roles need explicit grants. Managing a subscription also requires each old/requested entity's current read permission. The issuing human becomes its immutable sponsor. At delivery time, Directory independently checks active tenant/membership and the sponsor's current entity read grant; retaining a webhook-management permission is not required for an existing subscription to deliver.

| Method | Path | Behavior |
| --- | --- | --- |
| GET / POST | `/api/webhooks` | Paged configuration / create `{name,url,entityTypes}` |
| GET / PUT | `/api/webhooks/{id}` | Metadata / update `{name,url,entityTypes,isActive,expectedVersion}` |
| POST | `/api/webhooks/{id}/rotate` | `{expectedVersion}` → new signing secret |
| GET | `/api/webhooks/event-types` | Registered entity/operation choices intersected with caller read grants |
| GET | `/api/webhooks/deliveries` | Paged history, optional `subscriptionId` and `state` filters |
| GET | `/api/webhooks/deliveries/{id}` | Delivery metadata and attempt numbers, times, HTTP statuses and safe error codes |
| POST | `/api/webhooks/deliveries/{id}/retry` | `{expectedVersion}` → new bounded cycle for Failed/Suspended only |

Subscription input example:

```json
{"name":"ERP notifications","url":"https://receiver.example/hooks/crm","entityTypes":["customers.customer","sales.order"]}
```

Create returns 201 `{subscription,secret}`; rotation returns the same shape with a new secret. Store `secret` once in the receiver's secret storage. Other responses never contain it or its ciphertext and use `Cache-Control: no-store`. Signing keys are 256-bit random `whsec_...` credentials encrypted through ASP.NET Data Protection, with tenant/subscription-specific purposes. Rotation increments `secretVersion` and replaces the secret for the next attempt; subscription versions start at 1 and every update/rotation requires the current `expectedVersion`. Stale requests return 409, absent/invalid versions 400 and foreign/unknown IDs 404. There are at most 100 subscriptions per tenant. Disable instead of deleting; sponsor transfer is unsupported.

Eligible types are `customers.customer`, `contacts.contact`, `activities.activity`, `sales.opportunity`, `sales.quote` and `sales.order`; operations are Created/Updated/Deleted. Existing events predating subscription creation are not backfilled. Filters and active state are evaluated at fanout and checked again at dispatch. Notifications deliberately exclude business field values/names, actor identity, correlation data and Directory/Metadata/Integrations administrative changes. Consumers use their own scoped API credentials to retrieve readable business data. A payload is:

```json
{"schemaVersion":1,"eventId":"<source-event-id>","tenantId":"<tenant-id>","entityType":"customers.customer","entityId":"<customer-id>","operation":"Updated","occurredAt":"<UTC timestamp>"}
```

POST requests use `Content-Type: application/json; charset=utf-8` and these headers:

- `X-OpenNexus-Event-Id`: canonical source event ID, shared across subscriptions.
- `X-OpenNexus-Delivery-Id` and `Idempotency-Key`: stable delivery ID, unique per subscription/source event pair.
- `X-OpenNexus-Timestamp`: current Unix seconds for this attempt.
- `X-OpenNexus-Signature`: `v1=` followed by lowercase HMAC-SHA256 hex over UTF8(timestamp + `.` + exact body). The HMAC key is UTF8 of the **complete** `whsec_...` secret; do not base64-decode it.

Receiver verification example (Python, where `body` is the exact received bytes):

```python
import hashlib, hmac, time

def verify(secret, timestamp, signature, body):
    if abs(int(time.time()) - int(timestamp)) > 300:
        return False
    expected = "v1=" + hmac.new(secret.encode("utf-8"), timestamp.encode("ascii") + b"." + body, hashlib.sha256).hexdigest()
    return hmac.compare_digest(expected, signature)
```

Reject malformed headers before calling this example. After verification, atomically deduplicate the delivery ID with the receiver's effect before acknowledging. Retries and replay preserve event/delivery IDs and exact payload; timestamps/signatures refresh. A crash after remote acceptance and before local commit can repeat HTTP. The guarantee is at least once, without cross-event ordering.

The hosted worker recovers due work from PostgreSQL after restart. Concurrent workers use row locks/SKIP LOCKED. HTTP 2xx succeeds; timeouts/transport errors, 408/425/429 and 5xx retry, at most five attempts per cycle with exponential delay. Redirects and other statuses fail terminally. No response body or exception text is persisted. Disabled, filtered or inaccessible subscriptions suspend pending work without HTTP; re-enable/regrant and explicitly replay. Failed signing-key decryption is terminal `SigningKeyUnavailable`; repair key access or rotate, then replay. Successful or already pending deliveries cannot be replayed. Each committed result/attempt and human replay has atomic audit/source evidence; webhook-generated events are ineligible, preventing feedback loops.

Destinations must use HTTPS on port 443, a DNS hostname and no credentials, query or fragment. IP literals/localhost are rejected; resolved private, loopback, link-local, multicast, documentation and transition addresses are blocked at connection time. Every attempt resolves again and connects only to a validated numeric address, retaining normal TLS hostname/certificate verification. Redirects, proxies, cookies and ambient credentials are disabled. The ten-second timeout covers DNS/connect/response headers; response bodies are ignored. Local tests replace controlled DNS/connector/transport seams, with no production bypass for private URLs.

Apply `20261212224016_InitialWebhooks` last. It creates the `integrations` schema and a supporting unique `(TenantId,Id)` index in `audit.entries` for restricted canonical-source FKs; this migration owns that physical index and removes it last on rollback. No existing business data is rewritten, no new container is required and application Redis caching remains absent.

Development persists its Data Protection key ring in the host's ignored `.local/webhook-keys`; Windows protects keys with DPAPI for the current account. Outside Development set `Webhooks__KeyRingPath` to persistent storage. Optionally set `Webhooks__KeyEncryptionCertificateThumbprint` to wrap keys with a certificate from the certificate store; this is mandatory on non-Windows production hosts. Keep the matching private certificate/key ring accessible to every replica (DPAPI account/machine boundaries still apply). Losing the ring or encryption certificate makes existing signing secrets unrecoverable. Do not commit the ring or real secrets; use deployment backup/access/encryption controls. Invalid production key settings fail startup.

Examples: [Webhooks.http](src/Host/OpenNexusApi/Webhooks.http). Full contracts, security and acceptance evidence: [INT-02 specification](specs/webhooks.md). General jobs, inbound provider webhooks, broader search and Redis caching remain separate roadmap work.

## Directory access model

Profiles are global for the exact `(Issuer, Subject)` pair. Memberships, roles and role assignments belong to a tenant. Email addresses do not link identities automatically.

A tenant is a customer environment using the CRM. A Customers record is one of that tenant's customers or counterparties.

For humans, JWT supplies the authenticated identity and selected `tenant_id`. For machines, the verified API-key record supplies the tenant and service identity; see [API keys](#api-keys). **Token role/permission claims do not grant application rights**. Access is resolved from current tenant state, active membership and role permissions in PostgreSQL.

Changes take effect on the next request with the same JWT. Already running operations are not retroactively cancelled. Access snapshots are cached only inside the current request scope, never between requests.

Changing the active tenant requires an identity-provider token with a different signed `tenant_id`. The API does not issue its own tokens or accept a tenant-selection header.

### Administration rules

- Owner has every permission registered by modules in the current tenant.
- The system Owner role cannot be edited or deleted.
- Only an Owner may assign Owner membership.
- The last active Owner cannot be disabled or demoted.
- Administrators cannot grant or modify permissions beyond their current access.
- Roles from another tenant cannot be assigned; composite database foreign keys independently enforce this.
- An assigned role cannot be deleted until its assignments are removed.
- Membership/role changes hold a transactional tenant row lock. Domain methods evaluate invariants using facts read within that boundary.
- A non-provisioning request authorized before a concurrent tenant disable cannot restore that tenant after waiting for its lock.

### Directory endpoints

| Method | Path | Required access |
| --- | --- | --- |
| GET / PUT | `/api/me` | Authenticated issuer/subject; current profile/access or profile update |
| GET | `/api/tenants`, `/api/tenants/{id}` | Own active memberships/tenants; configured provisioners may also read a target tenant, including disabled/unjoined tenants |
| POST | `/api/tenants` | Configured provisioning administrator |
| PUT | `/api/tenants/{id}` | Current active tenant's `directory.tenants.manage`, or provisioning administrator |
| GET | `/api/permissions` | `directory.roles.read` |
| GET | `/api/roles`, `/api/roles/{id}` | `directory.roles.read` |
| POST / PUT / DELETE | `/api/roles`, `/api/roles/{id}` | `directory.roles.manage` |
| GET | `/api/memberships`, `/api/memberships/{id}` | `directory.members.read` |
| POST / PUT | `/api/memberships`, `/api/memberships/{id}` | `directory.members.manage` |

Tenant, role and membership lists return `PagedResult` with `page` starting at 1 and `pageSize` from 1 to 100. Membership creation takes the member's exact issuer and subject. Membership PUT replaces its role IDs and active state.

Examples: [Directory.http](src/Host/OpenNexusApi/Directory.http).

### Directory versions (DIR-02)

Tenant, profile, role and membership responses expose `version`, initially 1. Their PUT requests retain flat JSON and require `expectedVersion` copied from the latest read. For example, a role edit is `{ "name": "Reader", "permissions": ["customers.read"], "expectedVersion": 1 }`; a membership edit is `{ "isActive": false, "roleIds": [], "expectedVersion": 1 }`. Role DELETE requires `?expectedVersion=...`. Creation inputs for tenants, roles and memberships are unchanged.

A successful edit increments the root's version once, including a change to membership roles alone. A stale version returns 409; a missing/null/invalid version returns 400. Reload before resolving a conflict; the API does not automatically retry and overwrite the newer record. Failed writes create no additional audit or source events. System Owner, last-Owner, current-grant and tenant restrictions still apply.

GET `/api/me` returns `profile.id: null` and `profile.version: 0` when the exact issuer/subject profile does not yet exist. Use `{ "displayName": "Developer", "email": "developer@example.com", "expectedVersion": 0 }` only for first creation, producing version 1. Otherwise send the existing positive profile version; a concurrent first creation or positive version for a missing profile returns 409. Profiles are global across memberships: changing profile data or role permissions does not change every referencing membership's version.

Configured provisioning administrators can GET `/api/tenants/{id}` to learn the current version before restoring a disabled tenant. This exposes tenant details only; business data, roles and memberships still require ordinary tenant access. Tenant lists continue to show only the caller's own active memberships in active tenants. Full contract and verification: [Directory concurrency](specs/directory-concurrency.md).

## Customers endpoints

| Method | Path | Required permission |
| --- | --- | --- |
| GET | `/api/customers`, `/api/customers/{id}` | `customers.read` |
| POST | `/api/customers` | `customers.create` |
| PUT | `/api/customers/{id}` | `customers.update` |
| PUT | `/api/customers/{id}/basic-details` | `customers.update` |
| DELETE | `/api/customers/{id}?expectedVersion=1` | `customers.delete` |

The [OpenNexusWeb name search](specs/cross-module-search.md#opennexusweb-contract) accepts a human bearer token and a JSON body at `POST /api/search`. Customer and Contact read grants apply independently. Responses contain items and a continuation cursor without totals. Existing lists retain their own search rules.

Customers list accepts `page`, `pageSize`, optional `search` and `status`. Search matches case-sensitive substrings in name/email. Status is `Lead`, `Active` or `Inactive`.

Custom fields accept a JSON object up to 16384 characters, with tenant definitions, value validation and field permissions described below. The full `PUT /api/customers/{id}` replaces writable active custom field values; protected, archived and historical unknown values are preserved.

For basic edits use **only** `PUT /api/customers/{id}/basic-details`. Send `name`, `email`, `phone`, `status` and the observed `expectedVersion`. Missing email/phone become null and missing status defaults to Lead. Unknown properties, including `customFields` (even `{}` or null), return 400. Stored custom values stay untouched even if grants change between read and write. The response contains only currently readable fields.

Check for `update-basic-details` in `GET /api/metadata/entities/customers.customer/operations`. If absent or denied, keep the basic editor disabled. On 404 or 405 stop and report the unavailable operation or record. Never fall back to the full PUT, which can clear writable values even when custom fields are omitted.

Responses expose `version`, initially 1. POST is unchanged. PUT retains flat JSON and requires the positive version observed by the caller:

```json
{
  "name": "Acme Ltd",
  "status": "Active",
  "customFields": { "nip": "1234567890" },
  "expectedVersion": 1
}
```

Each successful edit increments once, including identical submitted values or Custom Fields-only edits. DELETE requires `?expectedVersion=...`. Missing/null/non-positive or malformed versions return 400; stale edits/deletes return 409 without extra audit/source events. An already deleted or foreign record returns 404 with valid input. Reload before resolving a conflict; no automatic retry replaces the client's version. Schema/row locks, field redaction and reference constraints remain in place. This request-contract change requires existing clients to send expectedVersion; see [Customers concurrency](specs/customer-concurrency.md).

Examples: [OpenNexusApi.http](src/Host/OpenNexusApi/OpenNexusApi.http).

Missing/invalid authentication returns 401, denied access returns 403, and records outside the current tenant return 404. Business conflicts and duplicate assignments return 409. Invalid request data returns 400 validation Problem Details.

## Contacts and Activities

Both modules use the same JWT/API-key/Directory access model and Wolverine middleware as Customers. Owner receives their registered operation permissions automatically; other roles need explicit grants.

| Method | Path | Permission |
| --- | --- | --- |
| GET | `/api/contacts`, `/api/contacts/{id}` | `contacts.read` |
| POST | `/api/contacts` | `contacts.create` |
| PUT | `/api/contacts/{id}` | `contacts.update` |
| PUT | `/api/contacts/{id}/basic-details` | `contacts.update` |
| DELETE | `/api/contacts/{id}?expectedVersion=1` | `contacts.delete` |
| GET | `/api/activities`, `/api/activities/{id}` | `activities.read` |
| POST | [`/api/activities/search`](specs/contacts-activities.md#global-activity-list-by-json) (global list, filters in JSON only) | `activities.read` |
| POST | `/api/activities` | `activities.create` |
| PUT | `/api/activities/{id}` | `activities.update` |
| PUT | [`/api/activities/{id}/basic-details`](specs/contacts-activities.md#activity-basic-details) (send subject, description, dueAt and expectedVersion) | `activities.update` |
| POST | `/api/activities/{id}/complete` (Task only, Planned or InProgress, body `{"expectedVersion":1}`) | `activities.update` |
| POST | `/api/activities/{id}/reopen` (Completed Task to Planned only, body `{"expectedVersion":2}`) | `activities.update` |
| DELETE | `/api/activities/{id}?expectedVersion=1` | `activities.delete` |

Contact creation takes `firstName` and `lastName` (required, up to 100 characters), optional `email` (320), `phone` (50), `jobTitle` (100), `customerId`, `isActive` (default true) and `customFields`. Search matches the full name or email using case-sensitive substrings. Lists also accept `customerId` and `isActive`.

Activity creation takes `subject` (required, up to 200 characters), `kind` (`Task`, `Note`, `Call`, `Meeting`), `status`, optional `description` (4000), `dueAt`, `startsAt`, `endsAt`, `customerId` or `contactId`, and `customFields`. An activity has zero or one target, never both. Lists accept `search` (subject/description), `kind`, `status`, `customerId`, `contactId` and inclusive `dueBefore`. Ordering is due time (missing values last), creation time and ID. Contacts order by last name, first name and ID. Both use `page`/`pageSize` (1-100) and `customField`/JSON-scalar `customValue` filters.

Submitting a customer link requires `customers.read`; submitting a contact link requires `contacts.read`, alongside the operation permission. This also applies to a complete PUT payload retaining a link. Unknown and foreign-tenant targets return a generic 400 validation error. Composite `(TenantId, Id)` foreign keys independently protect the database. Deleting a referenced customer/contact returns 409. Remove its links or delete the referencing records first; no activity history is cascade-deleted.

### Contact basic details

Use `PUT /api/contacts/{id}/basic-details` with a flat body containing `firstName`, `lastName`, `isActive` and the observed `expectedVersion`. Send `email`, `phone` and `jobTitle` to keep or replace them. Null or missing optional values clear them. Unknown properties, including `customerId` and `customFields` even when null, return 400. The customer link and stored Custom Fields stay intact. The response uses the existing field visibility rules.

Check `update-basic-details` in `GET /api/metadata/entities/contacts.contact/operations`. Reload on 409 and never fall back to the full PUT.

### Versioned edits and lifecycle

Responses include `version` (initially 1), `createdAt`, `updatedAt` and redacted `customFields`. Full PUT replaces record input values and requires the current version:

```json
{
  "expectedVersion": 1,
  "values": {
    "firstName": "Ada",
    "lastName": "Lovelace",
    "email": "ada@example.com",
    "isActive": true
  }
}
```

Activity PUT uses the same envelope with activity properties inside `values`. Each successful edit increments the version; a stale edit/delete returns 409. Missing/invalid versions return 400. Unknown or other-tenant IDs return 404. Custom Fields preserve protected, archived and historical unknown values according to the existing schema rules.

New activities start `Planned` (default) or `InProgress`. Either can move to `Completed` or `Cancelled`. A terminal activity may keep its current status or reopen to `Planned` before moving to another state. Completion records server UTC `completedAt`; repeating a completed state preserves that time, and reopening clears it. End time requires a start and cannot precede it. Date/time input is normalized to UTC; past due dates are allowed. There are no automatic reminders or calendar operations.

Form metadata is available at `/api/metadata/entities/contacts.contact` and `/api/metadata/entities/activities.activity`. Use those entity types when creating tenant Custom Field definitions. Examples: [ContactsActivities.http](src/Host/OpenNexusApi/ContactsActivities.http); design: [Contacts & Activities specification](specs/contacts-activities.md).

## Metadata and Custom Fields

Supported entity types are `customers.customer`, `contacts.contact`, `activities.activity`, `sales.opportunity`, `sales.quote` and `sales.order`. Modules register built-in metadata in code; tenants can add custom fields without changing C# entity properties or creating a migration for each field.

| Method | Path | Access |
| --- | --- | --- |
| GET | `/api/metadata/entities` | Active membership; lists only entities the caller can read |
| GET | `/api/metadata/entities/{entityType}` | Registered entity's read permission |
| GET | `/api/metadata/entities/{entityType}/operations` | Registered entity's read permission; operation definitions and current permission flags |
| GET | `/api/custom-field-definitions?entityType=customers.customer` | `metadata.fields.read` |
| GET | `/api/custom-field-definitions/{id}` | `metadata.fields.read` |
| POST | `/api/custom-field-definitions` | `metadata.fields.create` |
| PUT | `/api/custom-field-definitions/{id}` | `metadata.fields.update` |
| DELETE | `/api/custom-field-definitions/{id}?expectedVersion=1` | `metadata.fields.delete` |

Owner receives these registered permissions automatically. Other roles must be granted them explicitly. Administrative definition lists support `page`, `pageSize` (1-100) and `includeArchived`. IDs and keys are isolated by tenant; the verified JWT or API-key record supplies the tenant, never the input body.

Create a definition using an active Owner token or a role with `metadata.fields.create`:

```json
{
  "entityType": "customers.customer",
  "key": "nip",
  "type": "Text",
  "configuration": {
    "label": "Tax number",
    "description": "Company tax identifier",
    "required": true,
    "displayOrder": 10,
    "maxLength": 10
  }
}
```

The response contains the definition `id` and `version` (initially 1). Keys are lowercase snake_case, start with a letter and have at most 64 characters. They are unique per tenant/entity, including archived fields, and cannot collide with built-in field keys. Up to 100 definitions, including archived definitions, are supported per entity.

| Type | JSON value | Configuration |
| --- | --- | --- |
| `Text` | String | Optional `maxLength` from 1 to 4096; default 4096 |
| `Integer` | 64-bit integer number | Optional decimal `minimum` / `maximum` bounds |
| `Decimal` | Number representable by .NET decimal | Optional `minimum` / `maximum` bounds |
| `Boolean` | `true` or `false` | No text/numeric/choice constraints |
| `Date` | String in `yyyy-MM-dd` format | Calendar-valid date |
| `Select` | One configured string | Required `options` array |
| `MultiSelect` | Array of distinct configured strings | Required `options` array |

Choices support 1-100 distinct nonblank strings, each up to 100 characters. `required` rejects missing/null values, blank text and empty multiple-choice selections. Optional fields permit null. Values are not converted from strings to numbers or booleans. Value errors return HTTP 400 validation Problem Details with keys such as `CustomFields.nip`. Top-level duplicate custom field keys are rejected.

Fetch `/api/metadata/entities/customers.customer` to obtain built-in fields (including type, required/read-only state, length/format and status choices), active custom fields, their validation settings and `isSchemaConfigured`. Custom fields also expose `canWrite`, which describes field-level grants; the caller still needs the relevant Customers operation permission. Hidden field definitions are omitted from this form metadata.

### Operation capabilities (META-02)

The full entity response also includes `capabilityScope: "entity"` and `operations`. GET `/api/metadata/entities/{entityType}/operations` returns only `{entityType,scope:"entity",operations}` without querying field definitions or business records. The six registered types are Customers, Contacts, Activities, Opportunities, Quotes and Orders. Directory and Sales pipelines are not registered entities.

Each operation describes its stable `key`, `httpMethod`, `route`, unconditional `requiredPermissions`, current `isGranted`, `expectedVersionLocation`, `allowedRecordStatuses`, `initialStatuses`, `transitions`, `conditionalPermissions` and `constraints`. CRUD keys are `list/get/create/update/delete`. Customers adds `update-basic-details`. Sales adds `transition`, and Quotes also add `convert`. Mutations identify the actual version location: `body.expectedVersion` or `query.expectedVersion`.

For example, the Quote update entry contains:

```json
{
  "key": "update",
  "httpMethod": "PUT",
  "route": "/api/sales/quotes/{id}",
  "requiredPermissions": ["sales.quotes.update", "customers.read"],
  "isGranted": true,
  "expectedVersionLocation": "body.expectedVersion",
  "allowedRecordStatuses": ["Draft"],
  "initialStatuses": [],
  "transitions": [],
  "conditionalPermissions": [
    { "condition": "opportunity-selected", "requiredPermissions": ["sales.opportunities.read"], "isGranted": false }
  ],
  "constraints": ["custom-fields", "references"]
}
```

`isGranted` reports current unconditional permission prerequisites. A false conditional flag matters when that condition applies. It is not a verdict on a particular record/payload: a Sent quote still rejects editing, and a converted Draft order still rejects deletion. Combine the operation grant with readable Custom Field `canWrite` flags, conditional prerequisites and record rules; execution always checks again and may return 400/403/404/409. No record ID or tenant override is used by discovery.

| Condition | Applies when |
| --- | --- |
| `customer-selected`, `contact-selected`, `opportunity-selected` | The corresponding reference is supplied/retained on create/update |
| `contact-filter` | Filtering Opportunities by contactId |
| `reopening` | Reopening an Opportunity to Open, requiring pipeline read |
| `new-conversion-customer`, `new-conversion-opportunity` | Creating a new order from the quote's customer/optional opportunity; successful conversion replay retains its existing access rules |

Status graphs come from the Domain definitions also used by aggregate methods. Activity and Customer status changes use normal PUT; Sales lifecycle changes use the status endpoint. Quote Accepted→Converted belongs only to `convert`. Allowed transitions remain subject to validity dates, Lost reasons, selected stages, Custom Fields, references, conversion history/replay and current versions. Constraint codes name these extra checks without exposing record-specific decisions or hidden field names.

Supported operations remain visible with false flags for readable entities. Unreadable entities return 403 and are absent from entity summaries; unknown types return 404. Responses use `Cache-Control: no-store`; grant changes take effect on the next request with the same JWT or API key. Discovery writes no audit/events and needs no schema migration. Details and acceptance evidence: [entity capabilities](specs/entity-capabilities.md).

### Field permissions and updates

`configuration.readPermission` and `configuration.writePermission` may name existing registered permissions, or be null. A definition administrator may assign/remove/change a permission only while holding both the old and new configured permissions. A write requires both field read and write grants, plus the Customers create/update permission.

Hidden values are removed from every customer response, including create/update results and paginated lists. Fields the caller cannot write are preserved when omitted from PUT; explicitly supplying one returns 403. If a required field is inaccessible and has no existing value, creation is denied. Filters on hidden fields return 403, including count queries.

Update a definition with a complete configuration and its latest version:

```json
{
  "expectedVersion": 1,
  "configuration": { "label": "VAT number", "required": true, "maxLength": 12 },
  "isActive": true
}
```

PUT replaces configuration settings. Stale versions return 409. Entity type, key and type cannot change through this API. DELETE archives a definition and retains stored values and its reserved key. Restore it with PUT and `isActive: true` using its current version. Archived values remain readable under their read permission; new/changed values for archived fields are rejected.

Validation applies to future writes. Making a field required or restricting choices does not rewrite existing records; affected writable fields must be corrected on the next customer update. Hidden/non-writable historical values remain preserved.

### Existing JSON and scalar filters

An entity with no definition history stays in legacy mode and accepts the existing bounded JSON object. Creating its first definition enables schema validation: new/changed unknown keys are rejected. Historical unknown values can be submitted unchanged and are retained when omitted. Archiving all definitions retains schema mode. Active writable fields keep PUT replacement semantics: omission removes their values (and fails if required).

Customers list supports one equality condition, with `customValue` encoded as a JSON scalar:

```http
GET /api/customers?customField=nip&customValue=%221234567890%22
GET /api/customers?customField=employees&customValue=42
GET /api/customers?customField=is_partner&customValue=true
```

The field must be active, readable and defined for the current tenant; values must satisfy its scalar type and constraints. Null, array and object filters are rejected. Queries use parameterized JSONB containment in PostgreSQL, a GIN index and the normal tenant filter, before pagination/counting. `MultiSelect` filters, range filters, combined conditions and custom sorting are not implemented.

Definition mutations hold an exclusive transaction advisory lock per tenant/entity. Customers writes hold the shared counterpart through commit and validate the latest committed definitions. Customer updates also lock their own tenant-filtered row to preserve protected values during concurrent edits. Dynamic value validation runs inside that transaction; the normal mediator pipeline validates request shape and access first.

Examples: [Metadata.http](src/Host/OpenNexusApi/Metadata.http). Design and acceptance criteria: [metadata specification](specs/metadata-custom-fields.md).

## Sales

The module covers both CRM opportunities/pipelines and commercial quotes/orders. No frontend or product catalog is required: document lines are manually supplied product/service descriptions. Data writes use the same Wolverine authorization/FluentValidation pipeline, tenant isolation, metadata schema locks, append-only audit and source Outbox as the other modules.

| Method | Path | Permission |
| --- | --- | --- |
| GET / POST | `/api/sales/pipelines` | `sales.pipelines.read` / `.create` |
| GET / PUT / DELETE | `/api/sales/pipelines/{id}` | `sales.pipelines.read` / `.update` / `.delete` |
| GET / POST | `/api/sales/opportunities` | `sales.opportunities.read` / `.create` |
| GET / PUT / DELETE | `/api/sales/opportunities/{id}` | `sales.opportunities.read` / `.update` / `.delete` |
| POST | `/api/sales/opportunities/{id}/status` | `sales.opportunities.update` |
| GET / POST | `/api/sales/quotes`, `/api/sales/orders` | Corresponding `sales.quotes.read/create` or `sales.orders.read/create` |
| GET / PUT / DELETE | `/api/sales/quotes/{id}`, `/api/sales/orders/{id}` | Corresponding `read/update/delete` permission |
| POST | `/api/sales/quotes/{id}/status`, `/api/sales/orders/{id}/status` | Corresponding `update` permission |
| POST | `/api/sales/quotes/{id}/convert` | `sales.quotes.convert`, plus quotes.read, orders.create and orders.read |

Owner receives all 17 registered Sales permissions automatically. Other roles require explicit grants. Supplying a customer ID also requires `customers.read`; selecting a pipeline/stage requires `sales.pipelines.read`; selecting a primary contact requires `contacts.read`; linking an opportunity requires `sales.opportunities.read`. Unknown/foreign references return a generic 400, foreign record IDs 404, stale versions/state/reference conflicts 409. Missing authentication/grants return 401/403. Selecting a document's opportunity checks customer/currency compatibility and locks that opportunity; subsequent opportunity edits cannot invalidate existing links.

All four resources support validated `page` (1-1000000), `pageSize` (1-100) and `search`. Pipelines also filter `isActive`. Opportunities accept `pipelineId`, `stageId`, `status`, `customerId`, `contactId` (requires `contacts.read`), `currency`; documents accept `status`, `customerId`, `opportunityId`. Opportunities and both documents support the existing authorized `customField`/JSON-scalar `customValue` filter. Pipeline lists order by name/ID; opportunities by expected-close date (missing last)/ID; documents by creation time descending/ID. Search uses case-sensitive substrings.

### Pipeline and opportunity rules

Create a pipeline with `name`, optional `isActive` (default true), and 1-30 ordered `stages`: `{name, probability, isActive}`. Probability is 0-100 and stage names are distinct ignoring case. At least one stage must remain active. Pipeline names are unique per tenant ignoring case. Responses return server-generated stage IDs; include those IDs on subsequent PUT. PUT replaces the full configuration using `{expectedVersion, values:{name,isActive,stages:[...]}}`, retaining every existing stage ID. Archive old stages with `isActive:false`; omitted historical stages and IDs from another pipeline are rejected. DELETE removes only an unused pipeline; linked opportunities independently prevent deletion through composite foreign keys.

An opportunity takes title (200), pipelineId, stageId, amount, currency, optional customerId, description (4000), expectedCloseOn (ISO date) and customFields. It starts Open and snapshots stage probability. Changing stage takes that stage's current probability; renaming/reconfiguring a stage does not silently rewrite existing opportunity probabilities. Inactive pipelines/stages reject new selection; an existing opportunity may still close. Reopening requires an active selected pipeline/stage.

POST status uses `{expectedVersion,status,reason?}`: Open -> Won/Lost; Won/Lost -> Open. Lost requires a reason (1000). Won/Lost set probability to 100/0 and server UTC closedAt; reopening restores current stage probability and clears close data. Closed opportunities cannot be edited or deleted. PUT uses `{expectedVersion,values:{...complete input}}`; DELETE requires `?expectedVersion=...`. Customer/document links restrict deletion and incompatible customer/currency changes.

### Document amounts and lifecycle

Create a quote/order using title (200), customerId, currency, lines, optional opportunityId and customFields. Quotes also accept validUntil (ISO date); orders reject it. Lines contain description (200), quantity (0.001-1000000, up to three decimals), unitNetPrice (0-1000000000, four decimals), discountPercent and taxRate (0-100, two decimals; both default zero). A document requires 1-100 lines. Accepted currencies are PLN, EUR, USD, GBP and CHF; input is normalized to uppercase. Opportunity amounts allow two decimals and 0-1e12. There is no FX conversion or automatic tax-rate selection.

Each line net is quantity * unitNetPrice * (1 - discountPercent / 100), rounded to two decimals AwayFromZero. Tax is rounded from that rounded net * taxRate / 100; gross is net + tax. Totals sum rounded lines. Line net is capped at 1e12. For example, two units at 100 net with a 12.5% discount and 23% supplied tax produce net 175, tax 40.25 and gross 215.25. Amounts, numbers and totals in responses are server calculated; client-supplied totals are ignored.

Numbers use independent tenant/type/UTC-year counters: `Q-2026-000001` and `SO-2026-000001`. Allocation is a parameterized UPSERT in the business transaction, so concurrent creates have distinct numbers and rollback restores the allocation. The technical counter deliberately produces no business audit event. IDs, tenant, number, sourceQuoteId, versions, timestamps and status cannot be supplied on creation.

Quotes: Draft -> Sent -> Accepted/Rejected/Expired, with Sent -> Draft to revise. Sending or accepting after validUntil is rejected. Expired requires a past validity date and is an explicit action; no background expiry job runs. Accepted -> Converted is reserved for conversion. Orders: Draft -> Confirmed/Cancelled; Confirmed -> Completed/Cancelled. Only Draft content is editable/deletable. Converted orders are retained even while Draft to preserve the conversion identity; cancel them instead. There is no reopening of final quote/order decisions. State changes use `{expectedVersion,status,reason?}`; PUT and DELETE follow the same version pattern as opportunities.

### Quote conversion and Custom Fields

Convert an Accepted quote with `{expectedVersion,orderCustomFields?}`. The transaction locks the quote, validates customer/opportunity links, allocates a Draft order, copies commercial lines/totals and changes quote status to Converted, saving audit and source events atomically. Concurrent/repeated calls using the original accepted version return the same order with HTTP 200; other versions conflict. A unique tenant/source-quote index provides independent duplicate protection. The result uses the current order's state and current field redaction; replay never overwrites it.

Custom Fields schemas are separate for `sales.opportunity`, `sales.quote` and `sales.order`. Definition validation, protected-value preservation, response redaction and JSONB filters work as for Contacts/Activities. Quote fields are never blindly copied to an order. Supply orderCustomFields satisfying the current order definitions; validation or persistence failure leaves the quote Accepted and creates no partial order/audit/event/number allocation. Quotes and orders can evolve independently after initial conversion while retaining their provenance. Opportunity outcomes are independent; conversion/confirmation does not automatically mark a deal Won.

Apply Sales migrations after Operations and existing modules, including the latest Contacts migration; cross-context Customers/Contacts foreign keys are explicitly owned by Sales. This stage does not implement catalog pricing, payment/shipment/invoice records, public acceptance links, assignees or automation. Examples: [Sales.http](src/Host/OpenNexusApi/Sales.http). Contract and acceptance criteria: [Sales specification](specs/sales.md).

### Opportunity contacts (SAL-02)

Opportunity create/update inputs accept an optional `contactId`, and all opportunity responses return it. Each opportunity has at most one primary contact; a contact can appear on multiple opportunities. A selected contact must have the same customer as the opportunity, in the same tenant. Select a customer first; standalone contacts cannot be linked until assigned to that customer. Inactive contacts may remain or be selected for historical continuity.

Selecting or retaining a contact requires `contacts.read` alongside the existing Sales, pipeline and customer lookup grants. Missing, foreign, unassigned or customer-mismatched contacts return a generic 400. PUT keeps `{expectedVersion,values:{...}}`; include the complete input and `values.contactId`, using null/omission to clear the selection. Clearing does not require `contacts.read`. Version, lifecycle, protected fields and quote/order customer rules still apply.

GET `/api/sales/opportunities?contactId=...` filters with normal pagination and counts, and requires `contacts.read`. Unknown/foreign IDs produce empty results; an empty/malformed GUID returns 400. Ordinary Sales reads expose the stored contact identifier without expanding contact names or contact details and do not require a separate contact lookup grant. Revoked grants take effect on the next request.

A composite tenant/contact/customer FK independently prevents cross-tenant or customer-mismatched links and protects lookup/save races. A linked contact cannot be deleted or moved to another/no customer, including for closed opportunities: these attempts return 409 and roll back without extra audit/source events. Unlink the opportunities first, reopening them when needed. Other contact details and active state can change without rewriting opportunity versions. Contacts owns the principal unique index; apply its migration before Sales and roll back the Sales FK before removing that index. Existing opportunities receive null contactId without version or data changes. See [the full SAL-02 contract](specs/opportunity-contacts.md).

## Audit and reliable events

`TenantDbContext.SaveChanges` writes business changes, append-only `audit.entries` and immutable source IDs in `messaging.outbox` in one PostgreSQL transaction, including existing explicit module transactions. Apply `OperationsDbContext` migrations before module migrations. The five `SharedAuditOutbox` migrations only update EF snapshots; Operations owns the shared tables. Audit has a database trigger rejecting UPDATE/DELETE. It covers future writes; it does not reconstruct historical changes or audit raw SQL/bulk operations bypassing SaveChanges.

Audit records UTC time, entity type/ID, Created/Updated/Deleted operation, changed column names, verified issuer/subject (null for explicit system work), and trace correlation ID. It stores no previous/current field values, JSON keys/values, tokens or role grants. The actor identifiers are themselves identity data and require appropriate retention/access policies. Tenant creation/restoration is attributed to the actual target tenant, while global UserProfile changes have no tenant.

| Method | Path | Access |
| --- | --- | --- |
| GET | `/api/audit`, `/api/audit/{id}` | `audit.read`, current tenant only |
| GET | `/api/audit/me` | Authenticated issuer/subject, own global entries only |
| GET | `/api/events`, `/api/events/{id}` | `events.read`, current tenant only |
| POST | `/api/events/{id}/retry` | `events.retry`, queued/failed and unreceived only |

Lists accept `page` (1-1000000) and `pageSize` (1-100). Audit also accepts `entityType` (e.g. `customers.customer`), `entityId`, `operation`, inclusive UTC `from`/`to`. Events accept `status`: `Pending`, `Queued`, `Received`, `Failed`. Foreign IDs return 404. Replay returns 204, or 409 if pending/already received, and appends its own `Retried` audit entry. The catalog grants these permissions to Owner automatically; ordinary roles need explicit grants.

The relay uses `FOR UPDATE SKIP LOCKED` for concurrent workers. It hands a `RecordedChange(EventId)` to Wolverine's durable PostgreSQL outbox before marking the source queued. Wolverine publishes to durable RabbitMQ queue `opennexus.changes.v1` and receives through a PostgreSQL durable inbox. A unique receipt keyed by source event ID makes repeated notifications idempotent, including a crash between native handoff and source commit. The consumer resolves canonical data in the trusted store; it takes no tenant or business payload from headers and needs no HttpContext.

`Pending` means waiting for handoff. `Queued` means Wolverine accepted durable responsibility, **not** that a consumer completed: broker outages, delayed retries or a native dead letter may still be outstanding. `Received` means all registered canonical subscribers accepted their local effects and the operational receipt committed. `Failed` means the source relay exhausted its handoff attempts. Webhook delivery has its own idempotency receipts and Pending/Succeeded/Failed/Suspended states. Source Received confirms local fanout acceptance, not remote HTTP success; examine `/api/webhooks/deliveries` for that result.

Relay defaults: 10 handoff attempts, exponential delays of 2 seconds up to 5 minutes, and polling every second. Configure `Outbox__MaxAttempts` (1-100) and `Outbox__PollIntervalMilliseconds` (100-60000). Cancellation retains the pending event. Broker outages are retried by Wolverine's native durable transport. Receiver exceptions retry after 1, 5 and 30 seconds, then enter Wolverine's PostgreSQL dead-letter storage. These policies apply only to the internal notification; inline business commands retain their existing failure behavior. Error codes in the tenant API exclude raw exception details. Native error storage is privileged infrastructure data and must not be exposed as an unfiltered tenant endpoint.

Development provisions the native `wolverine` storage schema and Rabbit topology on startup. EF business/Operations migrations remain explicit. Production disables automatic resource changes: with production database, AMQP and identity-provider configuration set, provision resources before starting the API:

```powershell
dotnet run --project src/Host/OpenNexusApi --no-launch-profile -- resources setup
```

JasperFx tooling is enabled by the host. Use `-- help` and `-- storage --help` to inspect installed storage commands. Avoid `storage clear`, `storage rebuild` or resource teardown on a populated deployment: they remove message data. Inspect native dead letters through Wolverine's privileged `IDeadLetters` tooling, fix the cause, then use the tenant replay API for a known source event. Replay retains its source ID; the existing native failed envelope remains available for diagnosis.

Delivery is **at least once**. New integration subscribers need a separate subscriber receipt key and an atomic receipt + local effect, or an external provider idempotency key. Do not equate transport deduplication with exactly-once external side effects. Retention, archival, monitoring/alerts and specific business integrations are separate follow-up work. Design: [audit and reliable events](specs/audit-reliable-events.md). Examples: [AuditEvents.http](src/Host/OpenNexusApi/AuditEvents.http).

## Production configuration

See the [staging runtime image and isolated smoke test](specs/staging-image.md) for the build, dependencies and separate setup operations.

Configure the database, trusted identity provider and audience using environment variables or your deployment's secret store:

```text
ConnectionStrings__Postgres=Host=...;Database=...;Username=...;Password=...
ConnectionStrings__RabbitMq=amqps://user:password@rabbit.example/vhost
Authentication__Schemes__Bearer__Authority=https://your-identity-provider
Authentication__Schemes__Bearer__Audience=opennexus-api
Directory__ProvisioningAdministrators__0__Issuer=https://your-identity-provider
Directory__ProvisioningAdministrators__0__Subject=your-administrator-subject
Webhooks__KeyRingPath=<persistent-key-ring-directory>
Webhooks__KeyEncryptionCertificateThumbprint=<certificate-thumbprint-for-shared-key-encryption>
```

An HTTPS authority/audience and persistent webhook key-ring settings are required outside Development. Use patched .NET 10.0.16 or later; the central Microsoft.Bcl.Cryptography dependency is pinned to 10.0.16 to resolve [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg). The identity provider handles sign-in and signed issuer/subject/active-tenant claims. The API manages application profiles, tenants, memberships and roles.

Use additional array indices for additional provisioning administrators. Do not commit real administrator identities to application settings.

Public traffic should use HTTPS. Configure trusted proxies and forwarded headers before HTTPS middleware when deploying behind a reverse proxy.

## Tests and migrations

```powershell
dotnet build OpenNexusApi.slnx
dotnet test OpenNexusApi.slnx
```

Domain unit tests require no database. API and direct-Wolverine integration tests use signed JWT validation, real API keys and temporary PostgreSQL and RabbitMQ instances through Testcontainers, applying all module migrations. They cover API-key scope/rotation/expiry, webhook signatures/destination controls/retries/replay/worker recovery, secret exclusion, validation, JSONB, access revocation, cross-tenant writes, foreign keys, escalation, field permissions, scalar filters and schema/Owner concurrency rules. Architecture tests check project references and actual Domain assembly dependencies.

If Docker CLI works on Windows but Testcontainers cannot connect to `docker_engine`, check `docker context inspect --format '{{.Endpoints.docker.Host}}'`. For the Docker Desktop Linux endpoint `dockerDesktopLinuxEngine`, use this session-only override in the URI format accepted by the .NET client:

```powershell
$env:DOCKER_HOST = 'npipe://./pipe/dockerDesktopLinuxEngine'
dotnet test OpenNexusApi.slnx
Remove-Item Env:DOCKER_HOST
```

Inspect model consistency after persistence changes:

```powershell
dotnet ef migrations has-pending-model-changes --project src/Platform/OpenNexus.Platform.Persistence --startup-project src/Host/OpenNexusApi --context OperationsDbContext
dotnet ef migrations has-pending-model-changes --project src/Modules/Directory --startup-project src/Host/OpenNexusApi --context DirectoryDbContext
dotnet ef migrations has-pending-model-changes --project src/Modules/Customers --startup-project src/Host/OpenNexusApi --context CustomersDbContext
dotnet ef migrations has-pending-model-changes --project src/Modules/Metadata --startup-project src/Host/OpenNexusApi --context MetadataDbContext
dotnet ef migrations has-pending-model-changes --project src/Modules/Contacts --startup-project src/Host/OpenNexusApi --context ContactsDbContext
dotnet ef migrations has-pending-model-changes --project src/Modules/Activities --startup-project src/Host/OpenNexusApi --context ActivitiesDbContext
dotnet ef migrations has-pending-model-changes --project src/Modules/Sales --startup-project src/Host/OpenNexusApi --context SalesDbContext

dotnet ef migrations has-pending-model-changes --project src/Modules/Integrations --startup-project src/Host/OpenNexusApi --context IntegrationsDbContext
```

## Adding a module

Read [AGENTS.md](AGENTS.md), the [DDD skill](../.agents/skills/crm-ddd/SKILL.md) and the [Wolverine skill](../.agents/skills/crm-wolverine/SKILL.md). The repository includes 16 project skills in English and a [feature specification template](specs/_template.md).

1. Specify the bounded context, aggregates, invariants, DTO contracts, tenant access and acceptance tests.
2. Create the module implementation project and a separate Domain project under `src/Modules/<Name>/Domain`.
3. Reference only `OpenNexus.Platform.Domain` from Domain. Exclude `Domain/**/*.cs` from the implementation project's compilation and reference its Domain project.
4. Implement a public, parameterless `IModule` with a unique ID; register module persistence, validators, permission names and supporting services there.
5. Declare public commands/queries deriving from the shared access-controlled request types. Use public concrete classes ending in `Handler`, with `Handle`/`HandleAsync` methods accepting the request as their first parameter. Keep HTTP adapters thin and use explicit `InvokeAsync<TResponse>` calls.
6. Register request validators or `AddInputValidation<TRequest,TInput>()`; paged queries use `PagedRequestValidator<T>`.
7. Add projects to the solution and the module implementation reference to the host. Module discovery registers `IModule`; the host includes registered module assemblies in Wolverine handler discovery.
8. Add migrations, domain tests, API/security tests and architecture checks.

For custom-field-capable entities, register `EntityMetadata`, consume the shared `ICustomFieldService`, and follow the Customers transaction/locking, validation and response-redaction pattern. Definition storage belongs to Metadata; do not query its DbContext from another module.

Keep module implementation dependencies isolated. Extract BCL-only `PublicContracts/OpenNexus.Modules.<Name>.Contracts.csproj` assemblies for cross-module contracts, exclude their source from implementation compilation, and reference only those public assemblies across modules. Dependency tests enforce this boundary. Domain still references only the shared kernel.

Preserve the transactional audit/source Outbox when adding a module: derive from TenantDbContext, pass IAuditActor, call base.OnModelCreating and apply Operations migrations first. Add idempotent subscribers for new business effects using the delivery design below. Redis caching, search, workflows and the frontend remain future work.

Design documents: [Directory & Access](specs/directory-access.md), [DDD refactor](specs/ddd-refactor.md), [Wolverine refactor](specs/wolverine-refactor.md), [local infrastructure](specs/local-infrastructure.md), [AI development](specs/ai-development.md).
