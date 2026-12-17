# OPS-01 • Internal staging foundation

The offline base is for review only. Render a dedicated namespace, internal Services, persistent storage and inactive workloads. Keep credentials, hostnames, storage choices and approved image digests outside the base. Generate and verify a real EF SQL package independently of API startup. No ingress, public ports, deploy automation or live cluster access.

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

[Staging data lab](../../.github/workflows/staging-lab.yml) runs on relevant pull requests on a fresh GitHub-hosted Ubuntu runner. [The script](../ci/k3s-lab.sh) checks Linux amd64 binaries against pinned SHA-256 values from [k3d releases](https://github.com/k3d-io/k3d/releases/tag/v5.9.0) and [Kubernetes](https://dl.k8s.io/release/v1.37.3/bin/linux/amd64/kubectl.sha256) and checks the Rancher k3s image digest. It creates one 3700 MiB node with a loopback API and a private kubeconfig. The operator rehearsal creates opennexus-staging only inside this disposable cluster and pins dependency image digests. The runner discards the cluster and temporary files on exit.

The check requires the original bound RWO volumes, PostgreSQL row, RabbitMQ vhost and private data file modes after changing both pod UIDs. It checks pod fsGroup and records volume root ownership separately because local-path behavior cannot certify a different storage driver. A setup client must resolve and connect to both services. An unrelated client must fail on the same numeric service addresses. This covers same-namespace ingress only. Cross-namespace probes, durable messages across restarts, key ring recovery and target cluster verification remain separate gates.

### Offline first boot rehearsal

From api/ with the release tools, kubectl and OpenSSL, use the approved absolute package directory and independently trusted digest. Only the explicit disposable namespace is accepted.

```bash
fixture=$(bash staging/render-lab.sh opennexus-lab "$release" "$approved_digest")
```

This optional package mode verifies the release before generating 34 objects, including immutable generated ConfigMaps and Secrets, with both Jobs suspended. It writes private.yaml and a sibling first.sql in a new private directory. Never print, commit or transfer these files. Delete both after the lab. Rendering never contacts a cluster. The one-day certificate and placeholder authority are lab-only. Treat all sibling password files as sensitive and remove the entire temporary directory.

The GitHub lab builds its own test pair and decrypts and imports the verified pair into the disposable node. Only there do explicit lab flags permit first boot. Require a fresh namespace, successful storage and policy checks and creation of a new role and database. Any collision stops execution. Resume migrate once, check completion and eight EF histories, then resume setup once and check the Wolverine outgoing table and durable queue. The internal first start then brings up identity, API and Web. Destroy the entire lab on failure.

For staging, require separate operator approval of the exact SQL digest, target and backup before migration, and separate setup approval conditional on passing history verification. The lab flags never authorize either operation on a real system. Prepare independent credentials, trust, image provenance and storage as described above. The internal operator path below requires separate explicit gates.

**Recovery.** Stop writers and keep Jobs suspended. Preserve volumes, credentials, certificate and key ring together. Check storage ownership and migration history before replay. Restore a matched, tested snapshot for incompatible schema changes or lost data. Roll back only to compatible application images. Never reset a broker or initialize over an existing database to repair a permission failure.

### Offline release

Run [release.sh](release.sh) from a reviewed tooling commit on a fresh dedicated Linux amd64 builder. Use Git, GNU tools, jq, Node 24, npm, the [API SDK](../global.json) and local Docker with public network access. Use no credentials, private settings, Git URL rewrites, shared writers or remote daemon. The script fetches only the two reviewed public commits into temporary trees, uses the existing Docker build contexts and generates SQL from that API checkout. Both tags contain the full API and Web SHAs. Change the two pins together under review after checking compatibility. The initial API tree under api/src and api/image matches the revision used in Web #44. Packaging does not rerun browser tests.

```bash
release=$(mktemp -d)/pair
bash staging/release.sh build "$release"
cat "$release/release.txt"
```

Require successful completion. Discard incomplete output. Record the printed SHA-256 of release.txt in an independent trusted approval channel together with the reviewed pair. Transfer only release.txt, api.tar, web.tar and sql/{revision,migrate.sql,SHA256SUMS}. Keep the directory private and immutable. Builds can differ in bytes. The digest authenticates this particular build only when obtained independently. A checksum beside the files alone cannot establish origin.

### Encrypted handoff

After review and merge, the repository owner can explicitly dispatch the staging lab workflow on main. Supply the reviewed full main SHA, the uppercase 40-hex primary fingerprint verified directly by the recipient and the release_ciphertext approval. Set STAGING_PUBLIC_KEY to that single ASCII-armored **public** encryption key in repository variables beforehand. Keep the private key on the recipient machine. A PR only rehearses the round trip with an ephemeral key. The manual run seals the same verified six files exercised on k3s after all checks. Approving upload means accepting that the encrypted artifact may be downloaded by anyone with repository read access. Retention is one day. No credentials or operator inputs belong in this package.

On the recipient machine, obtain the encrypted file from that successful authenticated Actions run. Verify repository, revision, pair pins and workflow. Use the ciphertext SHA-256 printed for opennexus-pair.gpg and the release.txt SHA-256 from that run, independently of the downloaded files. Use trusted scripts from the reviewed revision. Discard incomplete output on failure.

```bash
bash staging/delivery.sh open /secure/opennexus-pair.gpg "$cipher_sha" "$digest" /secure/pair
```

If receiving elsewhere, stage the verified private directory and reviewed tools through authenticated private transport to the node. No build, repository token or recipient private key is required there. First boot rechecks the manifest and both containerd config IDs, rejects conflicting tags and imports absent images only with approval.

### Named HTTPS first start

The sole operator origin is https://crm-demo.avero-ui.org and the permanent issuer is https://crm-demo.avero-ui.org/auth/realms/opennexus. Keycloak, the UI, API and Directory must agree before first use. Identity binds issuer and subject. Inside the API pod a host alias routes this name to a TLS sidecar with a private one-year certificate explicitly trusted by the API and host proxy. Keep the public listener’s private key on the node outside Kubernetes. Plan coordinated internal certificate and trust rotation before expiry.

Prepare a fresh single-node Linux amd64 k3s with local-path, working policy enforcement, encrypted Secrets and protected backups. Require Bash, GNU tools, Python 3, jq, kubectl, ctr, OpenSSL, curl, tar and nginx. Check MemAvailable in /proc/meminfo repeatedly at normal peak alongside node pressure, storage and existing workloads. **2.2 GiB fails** the 3145728 KiB gate before import or provisioning. Increase capacity or use a separate node. Two CPUs, 12 GiB free at /var/lib/rancher/k3s/storage and 1 GiB free for state are also minimum checks. Allow additional space for images and backups. The lab limits node CPU and does not establish memory fit. Pinned dependencies need official registry access if absent.

### Operator entry point

Use a reviewed root-owned checkout and authenticated release on the local node. Run from api/ with a clean trusted root environment on Debian-compatible Linux. Without arguments `bash staging/operator/start.sh` reports capacity, local cluster UID, storage and site prerequisites without provisioning or changing nginx. It may use temporary files and normal client caches. It reads /etc/rancher/k3s/k3s.yaml (static default context on loopback 6443), system CA roots and, if present, fullchain.pem and privkey.pem in /etc/letsencrypt/live/crm-demo.avero-ui.org. Require protected root-owned paths and an unencrypted matching key. Require seven days of validity. Diagnostics never change port 80 or contact a CA.

Require one public A address bound locally, a stable www.avero-ui.org response, an explicit listen 443 ssl default_server, an existing /etc/nginx/conf.d/*.conf include, no CRM site or pending nginx edits and free loopback 18443 for provisioning. Independently confirm the target UID and manifest digest. Approve backups, import, migration, setup, the chosen initial owner and named vhost together. First issuance also requires a reachable port 80 with an explicit HTTP default_server, a stable www and default HTTP response, root-owned /var/www, Certbot with webroot and --no-directory-hooks support, its existing /etc/letsencrypt/renewal-hooks/deploy directory and enabled, active certbot.timer. The reviewed checkout must remain at a fixed root-controlled path. The script neither installs Certbot nor starts a timer.

The optional final flag authorizes the new named HTTP site, agreement to the [Let's Encrypt terms](https://letsencrypt.org/repository/), account registration without email if needed and installation of the deploy hook. Omit it to use a supplied lineage without registering a hook. The single invocation includes preflight.

```bash
bash staging/operator/start.sh --approve-backup-import-migrate-setup-owner-site "$cluster_uid" "$owner" /secure/pair "$digest" --accept-http01-tos-no-email
```

The wrapper derives the origin and IPv4, copies local kubeconfig, trust and listener material, generates a two-year private webhook protection certificate and passwordless PFX, then calls first-boot.sh. It reserves /var/lib/opennexus-staging with mode 0700. Back up the entire directory privately. Never remove it for a retry, including after an interrupted preparation. Plan webhook key rotation and preserve decryption material. A four-argument first-boot.sh preview remains available for previously prepared inputs.

With approval and no existing lineage the script creates opennexus-http01.conf and /var/www/opennexus-http01, serves only ACME token paths, probes the challenge and compares HTTP and HTTPS baselines. It uses certonly with webroot and one DNS name. Failure attempts to remove only this run’s new site and empty webroot and reloads nginx. Inspect any partial Certbot state before recovery. Successful issuance keeps the HTTP route for renewal even if later provisioning fails. An existing valid lineage skips issuance and retains its original renewal method. An incomplete or invalid one stops the run.

After successful provisioning the dedicated deploy hook calls --renew only for this exact RENEWED_LINEAGE. Repeating `bash staging/operator/start.sh --register-renew` verifies or repairs a missing hook after completion without provisioning again. Conflicting files are never overwritten. The hook requires completed state and an unchanged CRM site. It locks the certificate directory, validates a private copy, atomically switches the current symlink and checks the served certificate, discovery and existing sites after graceful reload. On failure it attempts the same checks with the prior version. Inspect any nonzero result and retain protected prior versions for recovery. A hard kill or failed rollback requires operator inspection. Monitor renewal independently. The lab simulates the Certbot CLI and CA, exercises real HTTP token retrieval and runs the installed hook. It cannot prove public reachability or timer execution.

After initialization the script exclusively adds opennexus-staging.conf, checks syntax and gracefully reloads nginx. It verifies discovery, www status/body and leaf and default no-SNI leaf. A failed activation attempts to remove only its own drop-in and reload the prior configuration. Inspect the active proxy after any failure. The lab uses synthetic DNS mappings and SNI on the simulated node, rejects a mismatched certificate, exercises Chrome login and tenant access and checks private routes. Live DNS, host compatibility and certificate issuance require separate verification.

An exclusive state directory and fresh namespace creation guard the first run. Never delete either to retry. Inspect state/phase, state/target, Job outcomes and migration histories after interruption. Keep all state and inputs offline under restricted ownership, including the initial owner password (state/password), private manifest, globals, SQL dumps and key archive. Deliver that one-use password privately. A separate provisioner pod expires after 180 seconds and has no Service. It assigns the human Owner using exact issuer and generated subject, disables its own membership and exits. Normal API instances never get the provisioning grant. The bootstrap OAuth client remains unprivileged after handoff. Preserve and secure its credential as well.

The rehearsal checks refusal after simulated interruption and completed initialization, then restores both database dumps under new names on the disposable instance with existing roles. It runs with runner-private files and a k3d context. This is not a bare-machine restore. For recovery isolate all writers, restore globals on a fresh compatible instance, restore both databases with their original owners, restore matching credentials and protected keys and verify identities and histories before cutover. Broker messages, later user changes and post-rotation passwords require ongoing backups. Do not replay initialization or use these first-boot snapshots after accepting traffic.

### GHCR delivery

The optional public channel uses the same reviewed source pins as the private release. Web runs unchanged. The API adds one read-only layer containing the reviewed migration SQL and a binding to both source SHAs and the Web manifest digest. It contains EF history writes and the initial empty job checkpoint. The private role bootstrap, deployment values and credentials are never part of this layer. The schema becomes public with the API. Review SQL and update its pinned hash in both checks when changing the pair.

After independent review and green main push CI, the repository owner can dispatch **Staging data lab** on main with its exact reviewed_sha, publish_ghcr enabled and release_ciphertext disabled. The publication job rehearses the pair against a loopback registry, checks inherited layers against the pinned vendor images, checks added files across layers and scans metadata and credential markers. These checks complement source review. Only after k3s, recovery and Chrome pass does the final step push both tested manifests to ghcr.io/szydlaczek/opennexus-web and ghcr.io/szydlaczek/opennexus-api. No other artifact is released. If either push fails, reject the release, including any partial push.

[GitHub defaults new packages to private](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-container-registry). Confirm both digests against the authenticated successful run summary, review package access, then explicitly make both packages public in their respective [package settings](https://docs.github.com/en/packages/learn-github-packages/configuring-a-packages-access-control-and-visibility). Treat disclosure as irreversible. The workflow never changes visibility.

Use the 64 lowercase hex characters for **api/manifest.json** from the approved run as the trust anchor. Do not obtain it from a registry tag. On a clean independent machine with skopeo supporting --src-no-creds and --preserve-digests, verify both public downloads with `bash staging/release.sh fetch /private/new-pair "$api_digest"` from the reviewed api/ checkout, then compare the logged Web manifest hash to the same run. A fresh private destination is required. Reject any discrepancy before rollout.

On the staging node replace `/secure/pair "$digest"` in the operator invocation with `ghcr "$api_digest"`. Allow free temporary disk space for both images and locally reconstructed archives. No registry credentials, manual archive transfer or Docker daemon are required on the node. The operator authenticates the two registry manifests, checks the SQL pin, reconstructs the existing local release format and checks imported config IDs. The two delivery modes are alternatives for fresh targets. The private archive omits the extra layer and has a different API config ID. Never overwrite conflicting local tags.
