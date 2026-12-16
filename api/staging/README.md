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

The only extra egress is UDP/TCP 53 from migrate, setup, identity and api to pods labelled k8s-app=kube-dns in kube-system. On a separate authorized disposable cluster, verify those labels and resolver topology first. Require explicit disposable context and opennexus-lab namespace for every live operation. Check that an allowed client resolves postgres and broker, a pod without the client label cannot connect, and another namespace cannot reach them. Check ownership before and after replacing each pod. Confirm the same PVC identity, preserved database marker, durable queue and ring before moving to the next gate. A failed check blocks rollout.

### Disposable k3s check

[Staging data lab](../../.github/workflows/staging-lab.yml) runs on relevant pull requests on a fresh GitHub-hosted Ubuntu runner. [The script](../ci/k3s-lab.sh) checks Linux amd64 binaries against pinned SHA-256 values from [k3d releases](https://github.com/k3d-io/k3d/releases/tag/v5.9.0) and [Kubernetes](https://dl.k8s.io/release/v1.37.3/bin/linux/amd64/kubectl.sha256) and checks the Rancher k3s image digest. It creates one 4 GiB node with a loopback API, a private kubeconfig and only the opennexus-lab fixture. The data image tags follow the overlay and can change. The runner discards the cluster and temporary files on exit.

The check requires the original bound RWO volumes, PostgreSQL row, RabbitMQ vhost and private data file modes after changing both pod UIDs. It checks pod fsGroup and records volume root ownership separately because local-path behavior cannot certify a different storage driver. A setup client must resolve and connect to both services. An unrelated client must fail on the same numeric service addresses. This covers same-namespace ingress only. Cross-namespace probes, durable messages across restarts, key ring recovery and target cluster verification remain separate gates.

### Offline first boot rehearsal

From api/ with the release tools, kubectl and OpenSSL, use the approved absolute package directory and independently trusted digest. Only the explicit disposable namespace is accepted.

```bash
fixture=$(bash staging/render-lab.sh opennexus-lab "$release" "$approved_digest")
```

This optional package mode verifies the release before generating 34 objects, including immutable generated ConfigMaps and Secrets, with both Jobs suspended. It writes private.yaml and a sibling first.sql in a new private directory. Never print, commit or transfer these files. Delete both after the lab. Rendering never contacts a cluster. The one-day certificate and placeholder authority are lab-only. Treat all sibling password files as sensitive and remove the entire temporary directory.

The GitHub lab builds its own test pair and imports the verified API archive directly into the disposable node. Only there do explicit lab flags permit first boot. Require a fresh namespace, successful storage and policy checks and creation of a new role and database. Any collision stops execution. Resume migrate once, check completion and eight EF histories, then resume setup once and check the Wolverine outgoing table and durable queue. The internal first start then brings up identity, API and Web. Destroy the entire lab on failure.

For staging, require separate operator approval of the exact SQL digest, target and backup before migration, then separate setup approval after history verification. The lab flags never authorize either operation on a real system. Prepare independent credentials, trust, image provenance and storage as described above. The internal operator path below requires separate explicit gates.

**Recovery.** Stop writers and keep Jobs suspended. Preserve volumes, credentials, certificate and key ring together. Check storage ownership and migration history before replay. Restore a matched, tested snapshot for incompatible schema changes or lost data. Roll back only to compatible application images. Never reset a broker or initialize over an existing database to repair a permission failure.

### Offline release

Run [release.sh](release.sh) from a reviewed tooling commit on a fresh dedicated Linux amd64 builder. Use Git, GNU tools, jq, Node 24, npm, the [API SDK](../global.json) and local Docker with public network access. Use no credentials, private settings, Git URL rewrites, shared writers or remote daemon. The script fetches only the two reviewed public commits into temporary trees, uses the existing Docker build contexts and generates SQL from that API checkout. Both tags contain the full API and Web SHAs. Change the two pins together under review after checking compatibility. The initial API tree under api/src and api/image matches the revision used in Web #44. Packaging does not rerun browser tests.

```bash
release=$(mktemp -d)/pair
bash staging/release.sh build "$release"
cat "$release/release.txt"
```

Require successful completion. Discard incomplete output. Record the printed SHA-256 of release.txt in an independent trusted approval channel together with the reviewed pair. Transfer only release.txt, api.tar, web.tar and sql/{revision,migrate.sql,SHA256SUMS}. Keep the directory private and immutable. Builds can differ in bytes. The digest authenticates this particular build only when obtained independently. A checksum beside the files alone cannot establish origin.

On the single amd64 node, use the same trusted verifier with the approved digest. Stop on any error, unexpected file, existing conflicting tag or image ID mismatch. Only after separate import approval, from the verified directory:

```bash
bash "$trusted_tools/api/staging/release.sh" verify "$PWD" "$approved_digest"
# Manual local imports only after verification
sudo k3s ctr -n k8s.io images import api.tar
sudo k3s ctr -n k8s.io images import web.tar
sudo ctr --address /run/k3s/containerd/containerd.sock -n k8s.io images list
```

Match both exact tags and the config digests inside their containerd manifests to the image lines (config SHA-256, distinct from registry manifest digests). For this offline path use those unique local tags with Never in the private overlay, including the same API for setup. Do not retag. Use the verified sql directory and the sql/migrate.sql hash in release.txt for the separate migration gate above. Review target backup and schema compatibility before any rollback. CI checks packaging and tampering only on PRs changing the script, discards the files and never imports or uploads them.


### Internal first start

[First boot](first-boot.sh) consumes a prebuilt release. From api/ on a trusted Linux amd64 workstation with the release verification tools, kubectl, OpenSSL and curl, the offline preflight is one command:

```bash
bash staging/first-boot.sh opennexus-staging "$release" "$approved_digest" "$private_inputs"
```

Supply a private absolute directory with origin (HTTPS IPv4 and a dedicated port from 1024 to 65535), edge.crt (public leaf), ca-bundle.crt (approved roots and required intermediates) and webhook.pfx (mode 0600, passwordless, private key). Keep the edge private key outside these inputs. The command checks the package, IP SAN, chain and webhook key match, renders inactive resources locally and discards temporary files. No kubeconfig, build, cluster call or listener modification. This preview cannot execute Jobs.

The GitHub lab invokes the same entry point with its own disposable context and explicit approvals. It exercises newly generated credentials, isolated databases, a dedicated broker vhost, separate setup and runtime users, migration and setup, then production-mode Keycloak with an empty opennexus realm and a public PKCE client. Loopback port forwards verify discovery issuer, API health and anonymous denial, Web settings and shell. These checks bypass the edge. They cannot validate browser authentication, tenant issuance or the target machine's capacity.

Before enabling staging writes, review pinned infrastructure images, private credential retention and restore, actual single-node resources, storage, namespace ownership and least-privilege runtime grants. Keep destructive storage probes lab-only. Require an independently identified cluster, a tested backup and explicit migration and setup approval. Reserve a separate free listener and verify default certificate selection without SNI as well as existing named SNI sites before and after any future edge change. Keep 80/443 untouched. Route only reviewed paths, exclude management endpoints and test exact issuer reachability, tenant claims, login and recovery before exposure.

### IP HTTPS and login

The [CI-only edge](../ci/edge/check.sh) uses the release Web image as a loopback nginx sidecar in the API pod. A disposable CA is trusted in the API and an isolated Chrome profile. Only that pod can reach Web and Keycloak through the lab policies. nginx rebuilds upstream headers, sends cookies only to the allowlisted login routes and forwards bearer credentials only to the API. Keycloak accepts forwarded headers inside this restricted lab only. Never copy its proxy trust or synthetic provisioning subject to staging.

The operator now generates one private realm with a tenant claim and a forced first-login password change. The temporary provisioner uses the edge token endpoint. Chrome exercises the actual UI and the signed tenant request must return Customers 200. The API must retrieve discovery and signing keys at the identical HTTPS issuer. The test checks the default IP certificate without SNI, refuses a different Host and private paths, and checks a simulated named 443 site before reload and after logout. Port forwards are loopback only. This does not establish external IP routing, firewall state, certificate availability or existing proxy compatibility.

**Pending owner bootstrap inputs.** Build the pair once on a trusted builder. Transfer the release directory and reviewed tooling privately in one authenticated file transfer. Obtain the approved manifest digest and tooling revision independently. There is no downloadable CI artifact. Verify before importing locally, including image IDs, and never build on the VPS. Require an explicit cluster identity and new namespace, approved pinned dependencies, capacity and storage checks under co-tenancy (2 CPUs, 3.7 GiB), private inputs above, retained credentials, tenant issuer/subject mapping, tested backup, and migration/setup approval. Do not enable public traffic until those gates and the edge are integrated. On interruption preserve the matched bundle, secrets and volumes. Inspect Job outcomes and all histories before any recovery. Never rerun fresh initialization over existing state. Restore a matched snapshot on inconsistency.

**Proposed public edge, subject to approval.** Reserve a free dedicated high port, excluding 30080 and existing listeners. Verify the IP SAN, private key match, chain, no-SNI default and existing named and default sites before opening the firewall. Keep administration private. Confirm the exact issuer from the API network and browser. Use a separate edge instance with explicit trusted upstreams. Do not modify existing 443.

[Let's Encrypt](https://letsencrypt.org/2026/03/11/shorter-certs-certbot/) supports IP certificates with Certbot 5.4+ webroot, the IP address option and shortlived profile (about six days). [HTTP-01 requires port 80](https://letsencrypt.org/docs/challenge-types/). Obtain separate approval to serve only the ACME challenge directory on the IP's existing HTTP listener, without changing other paths or virtual hosts. If unavailable, stop. Schedule renewal checks at least twice daily. On successful issuance use a [deploy hook](https://eff-certbot.readthedocs.io/en/stable/using.html#renewing-certificates) to validate and atomically switch the certificate pair, test config and [reload](https://nginx.org/en/docs/control.html) only the new edge. Verify the served fingerprint and chain, retain the last valid pair on failure and alert on failed renewal or approaching expiry. No ACME request or live listener change is included.


### Operator candidate for internal staging

This path creates a fresh **private loopback** instance only. It does not claim a public address or configure the host proxy. Its issuer is fixed to https://127.0.0.1:18443/auth/realms/opennexus. Do not use it for a future public issuer without first designing the permanent address and identity migration. Changing the issuer breaks existing identity bindings.

On a trusted builder from api/, use `bash staging/release.sh build /secure/pair`. Independently retain the printed digest and approved tooling revision. Verify with `bash staging/release.sh verify /secure/pair "$digest"`. Transfer the reviewed tooling and verified files privately. Use the offline import gate above. No package is uploaded by GitHub.

On a dedicated, reviewed single-node Linux k3s installation, reserve a root-owned 0700 directory /secure/inputs. Provide a trusted static 0600 kubeconfig for default context on local 6443, origin containing https://127.0.0.1:18443, owner containing the chosen lowercase username, the verified CA bundle, webhook.pfx and edge.crt as above, and matching unencrypted edge.key mode 0600. Use a privately trusted loopback certificate with at least one day remaining. Never pass credentials as arguments. Obtain the kube-system UID independently. Require at least 2 CPUs, 3 GiB available RAM, 12 GiB available at the default local-path storage and 1 GiB for state. These conservative floors may reject a shared 3.7 GiB host. Confirm actual headroom, storage ownership and encryption of Kubernetes Secrets and backups first. Images for PostgreSQL, RabbitMQ and Keycloak are selected by immutable index digest and require access to their official registries if absent.

Only after reviewing the target, backup, SQL, setup and owner, the single internal invocation from api/ as root is

```bash
bash staging/first-boot.sh opennexus-staging /secure/pair "$digest" /secure/inputs --execute "$cluster_uid" --backup-approved --migrate --setup --create-owner
```

An exclusive state directory and fresh namespace creation guard the first run. Never delete either to retry. Inspect state/phase, state/target, Job outcomes and migration histories after interruption. Keep all state and inputs offline under restricted ownership, including the initial owner password (state/password), private manifest, globals, SQL dumps and key archive. Deliver that one-use password privately. A separate provisioner pod expires after 180 seconds and has no Service. It assigns the human Owner using exact issuer and generated subject, disables its own membership and exits. Normal API instances never get the provisioning grant. The bootstrap OAuth client remains unprivileged after handoff. Preserve and secure its credential as well.

The rehearsal checks refusal after simulated interruption and completed initialization, then restores both database dumps under new names on the disposable instance with existing roles. It runs with runner-private files and a k3d context. This is not a bare-machine restore. For recovery isolate all writers, restore globals on a fresh compatible instance, restore both databases with their original owners, restore matching credentials and protected keys and verify identities and histories before cutover. Broker messages, later user changes and post-rotation passwords require ongoing backups. Do not replay initialization or use these first-boot snapshots after accepting traffic.
