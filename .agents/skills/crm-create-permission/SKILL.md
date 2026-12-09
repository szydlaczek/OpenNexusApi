---
name: crm-create-permission
description: Add or change OpenNexus permissions, API enforcement and role assignments without weakening tenant isolation.
---

# Permissions

Read the [conventions](../../../api/AGENTS.md), specification and [SecurityExtensions](../../../api/src/Platform/OpenNexus.Platform.Security/SecurityExtensions.cs).

- Use stable `<module>.<operation>` names, such as `customers.read`. Put constants and the public permission list in the owning module's `Permissions` directory.
- Register names and policies through `services.AddPermissions(...)` in the module's `RegisterServices`. The shared catalog defines available permissions, and Owner receives the entire catalog. Human access requires a verified identity, valid tenant, active membership and current Directory role permissions. API-key access intersects configured scopes, current sponsor grants and explicitly eligible catalog permissions; a machine is never Owner.
- New permissions are API-key ineligible by default. Use `allowApiKey: true` in `AddPermissions` only for deliberately machine-accessible operations. Directory and Operations administration remain ineligible. Use `HumanPermissionRequest<T>` for human-only commands/queries; `IdentityRequest<T>` is also human-only. Preserve both HTTP and direct Wolverine enforcement; see [API keys](../../../api/specs/api-keys.md).
- Add `RequireAuthorization(<permission>)` to each protected operation. The fallback policy alone is not an operation-permission or tenant check.
- Enforce access on the server; hiding a UI button does not replace an API policy. Module permission does not remove the need to check record ownership.
- The identity provider handles sign-in; profiles, memberships and roles belong to Directory. Token `permission` and `role` claims do not grant access. Permission changes must take effect on the next request with the same token.
- Default and fallback policies require active membership. Use `SecurityPolicies.AuthenticatedIdentity` only for explicit identity operations, the current user's profile/tenant list and bootstrap with additional checks. Do not use it for business data.
- A configured provisioning administrator can create and restore tenants but does not automatically gain access to their data. Preserve last-Owner protection and the prohibition on granting broader permissions than the actor holds.
- Do not change claim mapping, signature validation, issuer/audience checks or the tenant source while adding a permission.

Test missing authentication (401), missing database permissions (403), a missing/invalid tenant (403), valid permission and another tenant's data. Include a token permission claim without membership and role revocation for an existing JWT. Use actual signed JWT validation as in `ApiFixture`.
