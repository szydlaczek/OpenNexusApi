---
name: crm-create-page
description: Create or extend an Angular page for an OpenNexus module, aligning forms, lists and access control with the actual frontend and API.
---

# Module pages

Read the [conventions](../../../api/AGENTS.md), page specification and existing frontend instructions if the application has been created.

- This repository currently contains the backend; there is no Angular application or implementation of `CrudPage`, `CrudForm`, `PermissionGuard` or dynamic menus yet. Locate real implementations before using them.
- If the task includes creating the frontend, include that foundation in the specification and use the chosen stack. If the task covers only the backend, limit work to the necessary page/API contract and do not add a UI application as a side effect.
- In an existing application, reuse its tables, forms and routing instead of creating a second system. Use generic CRUD configuration only when the platform has a working renderer and definition model.
- Bind the form to input DTOs and API validation. Do not submit TenantId or audit values as editable fields. Dynamic field definitions must come from the actual metadata API contract; raw JSONB alone is not that contract.
- Lists use server pagination, filtering and sorting. Describe loading, error, empty-result, access-denied and update-conflict states where supported by the API.
- Control action visibility using the same permission names as the backend while retaining API authorization. Never treat a tenant identifier entered in an arbitrary form as a trusted security source.
- Provide accessible labels, keyboard interaction and errors next to the relevant fields. Register routes and menus through the existing mechanism; inspect the code before assuming a registry exists.

Verify the main user flow, validation errors, pagination and missing permissions. Use UI tests available in the project; Playwright remains planned until a working frontend and its test configuration exist.
