# Architecture and evolution guidelines

[简体中文](ARCHITECTURE.md) · English

This document records module boundaries and compatibility rules for feature development, database changes and pull-request reviews.

## Architecture at a glance

This is a **modular monolith**. A React UI talks to one Node.js / Express management service over HTTP. Its modules run in one process and persist local state in SQLite. Mihomo handles proxy traffic separately. Portable and container deployments use the same service entry point.

For a port edit, `PortDrawer` collects the node selection, `usePortActions` sends the request, and `server/routes/ports.mjs` dispatches to `embeddedCore.mjs` or `mihomoConfig.mjs`. Start with `shared/portConfig.js` for strategy rules shared by the UI and the server.

## Runtime boundaries

- `server/index.mjs` owns process signals and the shared start/stop API. Importing it opens no databases or sockets. Concurrent starts share one instance; a completed shutdown permits a new start.
- `server/runtime/application.mjs` opens stores, composes services and HTTP, prepares the core, listens and starts background work. Shutdown drains HTTP before stopping jobs and closing databases. Startup failures release acquired resources as well.
- In `server/runtime/`, `config.mjs` resolves startup settings and paths, `stores.mjs` owns SQLite handles, `services.mjs` wires domain services to adapters, and `background.mjs` serializes maintenance transitions.
- `server/http/app.mjs` registers middleware and routes. Health and sign-in precede authentication; preserve the v1 allowlist and register API 404s before the UI fallback.
- `server/routes/` separates HTTP routes by authentication, subscriptions, ports and system state.
- `server/http/` provides request context and consistent responses, not business rules.
- `server/security/` provides reusable security boundaries. Redact before returning errors, writing logs or exporting diagnostics.
- `server/database/` provides versioned migrations; individual stores declare their own ordered migrations.
- `server/automation/` owns the explicit v1 allowlist, OpenAPI, request validation and token storage. New UI endpoints do not automatically become token-accessible.
- `server/observability/` separates Controller access, storage and scheduling. Jobs hold recovery leases; background probes default to off.
- `server/proxySessions.mjs` and `server/proxySessionStore.mjs` own the proxy-use state machine and persistent cursor. `server/browser/` owns browser adapters and encrypted bindings, not node-rotation decisions.
- `server/recovery/` handles encrypted backups, diffs, signed plans, exclusion and rollback. `server/audit/` and `server/diagnostics/` handle redacted operational information.
- `src/api.js` is the browser API boundary for requests and error-response compatibility.
- `src/App.jsx` owns authentication, navigation and the workspace. Pages live in `src/pages/`, port-specific components in `src/components/ports/`, and state and request logic in `src/hooks/`. Logout unmounts the workspace and a new catalog request cancels the previous one.
- `src/domain.js` indexes nodes once per batch and reuses enriched rows when filtering. `Clock.jsx` updates only time consumers and computes uptime from the latest server sample.

## Database migrations

Subscription, login-session, proxy-use-session, browser-integration, API-token, audit and observation databases use SQLite `PRAGMA user_version`:

1. Versions increase consecutively from 1. Never modify published migrations.
2. Each migration runs inside one `BEGIN IMMEDIATE` transaction.
3. Before upgrading an existing database, perform a WAL checkpoint and create a sibling backup containing the old version and timestamp.
4. Failure must roll back without advancing `user_version`.
5. New migrations need tests for fresh databases, previous-version upgrades, rollback and data preservation.
6. Refuse to open newer unsupported schemas so old binaries cannot damage new data.

Migration backups are emergency upgrade rollback aids, not replacements for stopped-service data-directory backups or encrypted configuration exports. Configuration recovery packages exclude authentication, login sessions, active proxy-use sessions, browser API keys/bindings, tokens, audit events and observation history/settings.

## Proxy-use session boundaries

`session-round-robin` renders a `REJECT`-only group while idle. Start blocks and drains old connections, then follows the persistent cursor to find a healthy node different from the previous run. It commits `active` only after the Controller confirms that the group contains exactly that node. End blocks again, drains connections and commits `ended`. Launch IDs make start retries idempotent, and an old session ID cannot end a newer session.

Active bindings and cursors survive application/core restarts. Interrupted transitions become `recovery-required`; the service must not infer that a browser exited. Configuration recovery carries the port strategy but excludes active sessions and browser bindings, and refuses to run while a session remains open. A browser adapter ends the exact session only after confirming that its target window closed; uncertain status preserves the binding.

## Versioned API and recovery boundaries

`server/automation/contract.mjs` defines the 21 `/api/v1` operations. Application versions and API v1 evolve independently. Additive response fields are compatible; breaking changes require a new API major version. Unversioned endpoints reject API tokens. See [Automation](../AUTOMATION_EN.md) for scopes and CLI conventions, and [browser session rotation](BROWSER_SESSIONS_EN.md) for user-facing state-machine rules.

Configuration apply requires a signed, unexpired plan tied to the same package and configuration digest. Conflicting operations are excluded during changes. Subscription activation waits for core reload confirmation and restores snapshots/core configuration on failure. The database and external core are not a distributed transaction: rollback failures must be explicit, not described as unconditional atomic commits.

## API error contract

Successful responses retain each resource's structure. Failures use:

```json
{
  "error": {
    "code": "SUBSCRIPTION_REFRESH_FAILED",
    "message": "Subscription refresh failed",
    "detail": "Redacted, actionable diagnostic information",
    "requestId": "c534f90b-7a9b-4c15-8905-e88a477db736",
    "meta": {}
  }
}
```

- `code` is a stable machine-readable identifier.
- `message` is a stable user-facing description; actual UI/API messages may be Chinese.
- `detail` and `meta` are optional and must be redacted.
- Every request returns `X-Request-Id`. Safe client IDs are preserved; otherwise the server generates one.
- Never return raw subscriptions, complete subscription URLs, node credentials, authentication cookies, controller secrets or user home directories in errors.

## Change checks

For application/server changes, run at least:

```bash
npm test
npm run build
docker compose --env-file .env.example config --quiet
npm run docker:update
```

Database, error-response and security-boundary changes also require matching upgrade and leak-regression tests.
