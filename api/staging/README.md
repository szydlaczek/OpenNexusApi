# OPS-01 • Internal staging foundation

Review only. Render a dedicated namespace, internal Services, persistent storage and inactive workloads. Keep credentials, hostnames, storage choices and approved image digests outside the base. Generate and verify a real EF SQL package independently of API startup. No ingress, public ports, deploy automation or live cluster access.

## Offline review

From `api/` with kubectl 1.34.3 (Kustomize 5.7.1) and kubeconform 0.7.0:

```bash
kubectl kustomize staging/base > /tmp/opennexus-review.yaml
kubeconform -strict -summary -kubernetes-version 1.34.3 /tmp/opennexus-review.yaml
```

Expect 20 valid objects. The only cluster-scoped object is the new namespace `opennexus-staging`. Five single-instance Recreate deployments start at zero replicas. Both Jobs are suspended. All five Services are ClusterIP. No ingress, host networking, service account token, registry configuration or admin Service is included. Never apply the base directly or reconcile its zero replicas over running services.

## Required private overlay

1. Verify the intended cluster, unused namespace, namespace-only access controls, secret encryption, NetworkPolicy enforcement and storage backup/restore. Do not grant untrusted users pod creation or label control. Default deny permits only selected same-namespace PostgreSQL and AMQP flows through both ingress and egress checks. **Before startup** add reviewed resolver access for the actual cluster DNS. Issuer connectivity, proxy paths, ingress TLS and other outbound access require separate decisions. The base deliberately blocks them. Do not enable real webhook deliveries.
2. Pin approved images by digest using Kustomize images and review pull policy. All placeholders use Never. Match PostgreSQL 17 Alpine (UID 70), RabbitMQ 4 Alpine (100:101), Keycloak (1000:0, verify the chosen production build), [API](../specs/staging-image.md) (1654) and Web (101). Use the same PostgreSQL digest for migration and database, and the same API digest for setup and serving. Review resource requests, limits, PVC sizes and StorageClass for this environment. The sample single-node RWO volumes need ownership support. Check RabbitMQ cookie permissions and stable node name on restart. No HA or sizing claim.
3. Provision the following names in this namespace through the approved configuration process. No credentials or rendered private overlay belong in Git.

| Object | Required contents |
| --- | --- |
| Secret postgres-bootstrap | POSTGRES_PASSWORD for the database administrator on first initialization. Keep this credential away from clients. |
| Secret broker-bootstrap | RABBITMQ_DEFAULT_USER and RABBITMQ_DEFAULT_PASS for initial administration only. Create separate scoped credentials in a dedicated vhost. |
| Secret identity-database | KC_DB_USERNAME and KC_DB_PASSWORD for the owner of database `identity`. |
| Secret migration-database | `password` for the restricted owner `migrator` of database `opennexus`. |
| Secrets api-setup and api-runtime | Each provides ConnectionStrings__Postgres and ConnectionStrings__RabbitMq for its own role. Setup needs Wolverine schema and Rabbit topology creation. Runtime needs business, history, messaging and queue access without database administration. |
| Secret webhook-certificate | CurrentUser/My store files named by thumbprint with .pfx extension, usable by UID 1654 without an interactive password. Read-only mode 0440. Retain prior decryption keys. |
| ConfigMaps api-trust and api-settings | `ca-bundle.crt` containing system and approved trust roots. In api-settings set Webhooks__KeyEncryptionCertificateThumbprint, Authentication__Schemes__Bearer__Authority, Authentication__Schemes__Bearer__Audience and matching Authentication__Schemes__Bearer__ValidAudience. Persist the protected key ring separately on webhook-keys. |
| ConfigMaps identity-settings and web-settings | `public-url` is the future canonical HTTPS base including /auth. `staging.json` contains enabled, realm and clientId for Web. No client secret. Restart Web after changing this subPath mount. |

Keycloak uses production `start` with private HTTP for later TLS termination. PostgreSQL persists its realm and identities separately from the application database. The TCP probe only checks its listener. Plan one-time private admin bootstrap and removal, realm creation, public PKCE client, exact redirects, audience and tenant claims separately. Never import smoke identities. Match the browser and API issuer exactly to the discovery issuer under `/auth/realms/{realm}`. Preserve the exact `iss` and `sub` pair for Directory, including any separately approved provisioning identity. Never match by email. No admin route may be exposed. The Web runtime returns 404 for /auth and /api until a separately reviewed upstream routes them.

## Release gates

1. On a clean Linux checkout of the approved API commit with its SDK, local EF tool, GNU utilities and no private settings, generate an offline package into a **new** directory outside the checkout:

   ```bash
   dotnet restore OpenNexusApi.slnx
   dotnet tool restore
   package=$(mktemp -d)/sql
   bash staging/package-sql.sh "$package"
   (cd "$package" && sha256sum -c SHA256SUMS && cat revision)
   ```

   Review `migrate.sql` against the target history and backup. It concatenates idempotent EF scripts for Operations, Directory, Customers, Metadata, Contacts, Activities, Sales and Integrations in order. Offline generation uses Development with Compose disabled. No database connection or secret is needed. Confirm provenance independently of the checksums. Supply all three files as an immutable release-specific ConfigMap referenced as `reviewed-sql` and the approved SQL SHA-256 separately as `release-settings` key `sql-sha256`. Stop if the package exceeds the ConfigMap size limit. No package is embedded in the API image.
2. Start only PostgreSQL and RabbitMQ with one replica each. Through separately approved administration, create the two databases with distinct owners, restrict database CONNECT, prepare setup/runtime roles and the dedicated broker vhost. Confirm backups and persistence. Bootstrap variables do not rotate existing credentials.
3. With API replicas still zero, authorize only the release-specific `migrate` Job. It checks the package and runs psql against the internal application database with stop-on-error. Verify completion and all eight migration histories. Grant runtime access to the required objects. Separately authorize `setup` to run the API image with `resources setup`. Check Wolverine storage and RabbitMQ topology, then verify runtime grants. Jobs are one-shot. Use new names and reviewed inputs for each release. Never automatically resume after failure. Earlier contexts may already have committed. Inspect history and restore a tested backup if needed.
4. Only after private identity and routing prerequisites are met, verify Keycloak discovery, start API and Web, then test health, authentication and persistent data after restart. Verify the issuer from both browser and API and the absence of public management routes. Keep deployment automation, external exposure and production changes outside this review.

## Disposable storage rehearsal

Run the [existing image smoke test](../specs/staging-image.md#build-and-verify) on a clean checkout. It uses a local Unix Docker socket and fresh volumes. It creates synthetic credentials, one isolated application database and a broker, runs the release SQL package and `resources setup`, then starts the API. After replacing all three containers it checks the database marker and queue **before** provisioning again. Both passes require all eight EF histories and HTTP 200/200/401. The second pass also compares key file hashes without printing keys. The test shares one synthetic database owner for setup and serving. It does not validate deployment grants, Keycloak, decryption after rotation or message delivery.

The helper models an empty group-writable volume root (2770), once per volume. Workloads drop capabilities. PostgreSQL owns its nested PGDATA as 70:70 with mode 0700. RabbitMQ needs a stable hostname and node name, with its cookie owned by 100:101 and mode 0400. Recursive permission changes can make the cookie group-readable. Keep OnRootMismatch and verify actual CSI behavior. The API writes its ring as UID 1654. Docker volumes cannot prove RWO attach, fsGroup handling or network enforcement.

### Private data-only overlay

From `api/` with OpenSSL, kubectl and kubeconform, generate a first-boot fixture only for a **fresh disposable** opennexus-lab namespace:

```bash
fixture=$(bash staging/render-lab.sh opennexus-lab)
kubeconform -strict -summary -kubernetes-version 1.34.3 "$fixture"
```

The renderer accepts only this namespace and runs offline with no kubeconfig. Expect 23 valid objects including two temporary Secrets. Treat the mode-0600 output as sensitive. Never print, commit or upload it. Delete it after the exercise. Reuse the same file during a restart because generating a new password does not rotate an initialized volume. The overlay starts only PostgreSQL and RabbitMQ. Both images must be preloaded under the tested tags. No pulls are enabled. API, Web and identity remain at zero. The migration and setup Jobs stay suspended pending the separate inputs and approvals above.

The only extra egress is UDP/TCP 53 from migrate, setup and api to pods labelled k8s-app=kube-dns in kube-system. On a separate authorized disposable cluster, verify those labels and resolver topology first. Require explicit disposable context and opennexus-lab namespace for every live operation. Check that an allowed client resolves postgres and broker, a pod without the client label cannot connect, and another namespace cannot reach them. Check ownership before and after replacing each pod. Confirm the same PVC identity, preserved database marker, durable queue and ring before moving to the next gate. A failed check blocks rollout. No live cluster operations are included here.

**Recovery.** Stop writers and keep Jobs suspended. Preserve volumes, credentials, certificate and key ring together. Check storage ownership and migration history before replay. Restore a matched, tested snapshot for incompatible schema changes or lost data. Roll back only to compatible application images. Never reset a broker or initialize over an existing database to repair a permission failure.
