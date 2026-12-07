---
name: crm-create-widget
description: Add an OpenNexus module widget or UI extension through an explicit slot and context contract without depending on another module's implementation.
---

# Widgets and extensions

Read the [conventions](../../../api/AGENTS.md), extension specification and target page/extension-registry code when available.

- The frontend and widget injection engine are not implemented yet. Do not claim a slot works based solely on a name in the PDF, such as `customers.details.tabs`.
- If the task includes the extension foundation, define the slot contract: name, context type, extension identifier, order and permissions. Otherwise prepare the necessary contract or specification within the requested scope.
- In an existing engine, register the extension in its providing module. Pass minimal public context, such as a customer identifier; keep the widget independent of the page owner's private services or entities.
- Adding a new slot to a page explicitly extends its public API. Later modules using that slot should not modify the page's internals for each extension.
- Widget visibility respects permissions, and data fetching still uses protected tenant endpoints. Do not put confidential data in the context of hidden extensions.
- Handle no registered extensions, no data and individual widget failures so the rest of the page behaves according to the specification. Define deterministic ordering and duplicate-identifier behavior.

Verify rendering in the target slot, permissions and access to another tenant's data. Confirm the providing module does not introduce a reference to the host module's implementation.
