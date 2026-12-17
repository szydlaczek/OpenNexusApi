# OPS-01 • API runtime image

Build the Release host separately from its Linux runtime. Verify the actual image in the existing API job on disposable infrastructure. No publishing, deployment, real identities or cluster access. The image must run as a non-root user, exclude development configuration and start the API without migrations. Require healthy live and ready probes and a 401 from anonymous GET /api/modules.

## Build and verify

Run on a clean Linux checkout from `api/` with a .NET SDK satisfying [global.json](../global.json) (10.0.115 with latestPatch), Docker, Bash, OpenSSL, curl and GNU utilities. The existing API CI job performs these steps after tests.

```bash
dotnet restore OpenNexusApi.slnx
dotnet build OpenNexusApi.slnx -c Release --no-restore
dotnet tool restore
bash image/build.sh opennexus-api:local
bash ci/smoke-image.sh opennexus-api:local
```

The build uses the SDK on the runner and a [digest-pinned ASP.NET 10.0.16 Noble runtime](../image/Dockerfile). Review the runtime digest and SDK separately when patching. The publish step sends only assemblies, runtime manifests and the tracked non-secret base appsettings.json to Docker. Keep secrets out of project files. No SDK, developer settings, key store or migration entrypoint is needed in the image. This reproduces the build procedure, without promising byte-identical NuGet restores.

Run from a clean checkout with a local Docker socket. The smoke test creates disposable PostgreSQL 17 and RabbitMQ 4 containers and generates SQL from the Release build with the repository EF tool. Development is used only to generate offline SQL with Compose disabled. The test applies SQL only inside its temporary database. A separate invocation of the image runs `resources setup` before the Staging host starts. Synthetic credentials, a temporary self-signed certificate, test-only trust file and ephemeral key ring are confined to this test. The API port binds to loopback. The script removes test containers, volumes, network and temporary material on exit. The tagged image remains local.

The smoke test checks the process UID, runtime layout, HTTP status codes and a post-start PID 1 RSS sample in KiB on each pass. That sample excludes dependencies, load and later compilation. It cannot determine memory requests or limits. It recreates the containers with the same volumes and repeats SQL and setup. See the [storage rehearsal](../staging/README.md#disposable-storage-rehearsal). No real sign-in or end-to-end message delivery is exercised.

## Staging prerequisites

See the [inactive Kustomize base and release gates](../staging/README.md) for offline review.

- Run as the image user (UID 1654) with `ASPNETCORE_ENVIRONMENT=Staging`, HTTP port 8080 and a writable temporary directory. Leave local infrastructure disabled. Require HTTPS at the trusted ingress and keep plain HTTP private. Verify proxy trust and redirection before exposure. Swagger and OpenAPI are Development-only.
- Supply `ConnectionStrings__Postgres` and `ConnectionStrings__RabbitMq` through isolated secrets. PostgreSQL stores the application and Wolverine data. RabbitMQ carries durable changes. Redis has no active consumer here. Do not share databases, queues, vhosts or key stores with another environment.
- Set `Authentication__Schemes__Bearer__Authority` to the trusted HTTPS issuer and `Authentication__Schemes__Bearer__Audience` to the API audience. Valid discovery and signing keys are needed for JWTs. Only configure `Directory__ProvisioningAdministrators__0__Issuer` and `Directory__ProvisioningAdministrators__0__Subject` for an explicitly approved provisioning identity. No default administrator is required for startup.
- Set `Webhooks__KeyRingPath` to persistent, protected storage writable by UID 1654 and shared across replicas. Set `Webhooks__KeyEncryptionCertificateThumbprint` to a trusted certificate installed with its private key for that user (Linux CurrentUser/My). A thumbprint alone is insufficient. Provision trust and key material separately, retain decryption keys through rotation and verify recovery. Never reuse the disposable smoke trust configuration.
- Before rollout, use a separate privileged operation with reviewed backups and the matching release to apply the [eight EF migration sets](../README.md#database-migrations-and-terminal-startup) in order, then invoke the same image with arguments `resources setup` for Wolverine storage and RabbitMQ topology. Use separate runtime credentials after setup. Do not run schema setup on each replica or use the smoke scripts on persistent data.
- `/health/live` checks the running host. `/health/ready` checks PostgreSQL connectivity and pending EF migrations for Operations and the seven modules. Neither proves broker delivery, identity-provider availability or key recovery. Verify these separately before deployment.

## Offline release acceptance

Build only the reviewed API/Web commit pair from fresh public source trees. Bind both image tags to the pair and record image IDs, archive hashes and the SQL package from the API revision. Verification must require a separately trusted manifest digest and reject mismatched revisions, changed files and mixed releases before import. Test the package without publishing, connecting to a cluster or starting workloads.

## First boot rehearsal

Keep private rendering offline and leave both Jobs suspended. Require a fresh isolated namespace and approved release digest. On a fresh disposable cluster only, require explicit lab approvals, the storage and network checks, a successful migration with eight EF histories, then setup with observable Wolverine and RabbitMQ resources. Fail closed on existing state or failed checks. Keep application replicas stopped until these gates pass. Never publish the fixture.

## Internal first start

One entry point must default to offline validation of the approved release. Require explicit fresh target and backup, migration and setup gates for execution. Separate identity, migration, setup and runtime credentials. Verify the imported realm's issuer, API readiness and anonymous denial, and the Web shell and public settings. Only the explicitly approved operator flow may provision the initial owner and enable the named site.

## HTTPS rehearsal

On disposable k3s, require Chrome PKCE login through a dedicated named virtual host on shared 443, exact issuer and tenant verification, authorized API data and logout. Verify trusted discovery from the API, preservation of the existing no-SNI certificate, denial of administrative and management paths, and preservation of a simulated 443 site across reload. No public exposure or staging execution.

## Operator acceptance

Use one entry point for named staging and its disposable rehearsal. Check the approved pair, local cluster identity, node resources, local-path storage, certificate, free port, target absence and explicit gates before creation. Retain private recovery material. Refuse another invocation after any start regardless of Job status. Provision one explicit issuer/subject owner through Directory in a time-limited private process, remove bootstrap membership and verify denial on the serving API. Require logical backup restoration on disposable data. Use a supplied verified DNS certificate. Keep live issuance and deployments outside CI.

## Named staging edge

Only the approved HTTPS DNS origin may create a staging identity. Verify the same issuer from the API and browser. Install one exclusive named server on the existing IPv4 TLS listener only after preflight and successful internal startup. Preserve the existing www response and default certificate, reject mismatched SNI and Host, and fail closed on conflicts or invalid certificates. Exercise encrypted delivery and login on synthetic inputs without contacting public infrastructure.

## Operator wrapper

Default to read-only host diagnostics. Keep the 3 GiB available-memory floor. Require a verified local k3s identity, fresh target, approved release digest and explicit operator consent before creating private inputs. Derive the origin from the fixed domain, require its single public IPv4 on this node, validate the supplied certificate and generate local webhook protection. Reuse first boot. Exercise renewal with a failed reload, rollback, subsequent successful rotation and Chrome login on the disposable node. No live issuance or changes to existing sites.

## First DNS certificate

Only explicit HTTP-01 approval may request the fixed CRM name. Require working Certbot renewal scheduling, one dedicated webroot and a named HTTP server. Preserve existing HTTP and TLS defaults and www, fail on conflicting files, and undo newly added routing on issuance failure. Never reissue an existing lineage. Register one immutable-content, lineage-filtered deploy hook and test it twice, including rollback and Chrome login. The disposable rehearsal must never call a public CA.

## Anonymous registry delivery

Trust an independently approved API manifest digest from a reviewed main run. It must bind the exact Web manifest, both reviewed revisions and schema SQL. Audit all added layers and configuration against pinned bases before publication. Allow only two images from an owner-approved main run after successful checks. Test cold anonymous retrieval by digest, substitution refusal before import and activation through the existing operator on disposable k3s. Keep private delivery available. Never publish from a PR or change visibility automatically.
