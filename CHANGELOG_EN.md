# Changelog

[简体中文](CHANGELOG.md) · English

Public versions follow semantic versioning. This file records user-facing behavior; see Git history for implementation details.

## [Unreleased]

## [1.7.7] - 2026-12-29

- Fixed local subscription discovery when the desktop client stores a rotating IPv4 address instead of the provider hostname. Downloads still use the fixed HTTPS host. Manual upload validation is unchanged.
- Subscription lists now show the saved name, including “自由猫”, without replacing it with a generic label.
- Removed an unnecessary module ID from Roxy custom proxy settings.
- Normalized line endings in entry observation scripts to prevent verification failures on Windows.
- Docker and portable builds support direct upgrades from 1.4.1 through 1.7.6. This release does not include a separate Windows desktop installer or .ppm update.

## [1.7.6] - 2026-12-25

- Repairing a proxy entry on Windows now preserves device bindings, ADB mappings and the Android VPN. Connections may pause briefly during the reload. Entry checks still run, and a successful repair clears stale exit results for affected devices.
- Fixed detection of idle VPNs on Genymotion. The Android VPN consent prompt now has a 120-second countdown and a cancel button. For an unbound PPM tunnel, open the emulator's VPN settings from the device page.
- When a virtual DNS query over TCP fails, the Windows VPN gateway retries over HTTPS through the same proxy pool and resolver.
- Reinstalling the same Windows version in place preserves disabled device records awaiting cleanup. Cleanup resumes when the device comes online. Finish disconnecting devices before upgrading to a different version.

## [1.7.5] - 2026-12-25

- Updated Vite from 8.3.4 to 8.3.7 to address a development server security issue (GHSA-p4f5-76q4-ffq7). If running from source, update the checkout, run `npm ci` and restart the development server.
- Updated golang.org/x/net in the Windows TUN gateway from 0.52.0 to 0.55.0 (GHSA-5cv4-jp36-h3mw). Windows desktop includes the rebuilt gateway. If you installed a separate Windows gateway for portable or Docker use, update the source on the bridge PC, disconnect TUN, run `companion/build.ps1 -Gateway` and reconnect.
- Windows, Linux and macOS portable archives and the Docker image now ship as 1.7.5. Direct updates are supported from 1.4.1 through 1.7.4.

## [1.7.4] - 2026-12-24

- Windows desktop, Windows portable and the Windows bridge for Docker now recognize MuMu, Genymotion Desktop (QEMU) and BlueStacks 5. Select a pool, verify egress and restore settings per instance.
- Device access shows offline instances, disabled debugging and conflicting identities. TUN requires a verified local emulator running Android 10 or newer. Android 9 supports lightweight proxy mode.
- Docker users should update and restart the Windows bridge. Linux and macOS portable builds retain lightweight access for authorized ADB devices.

## [1.7.2] - 2026-12-22

- The Windows desktop app now offers “Repair entry” under My Proxies for Freecat nodes. The wizard waits for the official client to connect before collecting a new address. If the connection drops, you can retry in the same window.
- After you disconnect the official client, the wizard independently checks the certificate and exit country. Once you approve the change, it retests the node and local port and attempts to restore the previous settings if either check fails. You can repair primary and backup nodes separately.
- When the clipboard is busy, the app retries copying proxy addresses, subscription links and entry observation scripts. The most recent copy request takes priority.

## [1.7.1] - 2026-12-18

- **Upgrading from Windows desktop 1.7.0?** Run Setup or download the .ppm file and open it under Settings → System and diagnostics → Select update package. Keep the existing installation. Future desktop updates are available directly in the app.
- Click the version in the lower left to check GitHub Releases, read notes and track downloads. The app checks at startup and every six hours while running. Automatic background downloads are opt-in.
- The desktop app verifies checksums, publisher signatures and package versions. It waits for confirmation before stopping proxies, backing up data, testing the new version and restarting. Local updates and rollback remain available.

## [1.7.0] - 2026-12-18

- Added a Windows x64 desktop app for subscriptions, proxy pools, devices and monitoring. Setup supports repairs and rollback. App updates are signed. Docker migration is optional. Keep any higher-numbered desktop test installation in place because Setup blocks downgrades.
- MuMu supports full-device VPN and lightweight proxy modes. Full-device mode checks and installs companion apps as needed and requires Android VPN consent. The desktop installer bundles the required files. Portable and Docker deployments need separate Windows host setup.
- Entry IP observation is opt-in. Existing mappings remain active while candidates are verified separately. Automatic switching is disabled. For managed Docker, update the Windows scripts and reinstall the bridge to enable watcher recovery.
- Release notes link directly to each platform download. Each portable bundle contains its own SBOM and build information.

## [1.6.6] - 2026-12-16

- Choose a URL, YAML or a supported third-party proxy client when adding a subscription. Preview and copy the URL or replace the address of an existing subscription. Windows detects the current user's profile. A database file can also be selected manually.
- Added automatic entry IP synchronization and manual checks. An isolated core validates candidates. A new address stays on standby while the current route works. Managed Docker users need to update the local scripts and restart the Windows bridge to detect live connections.
- Home and My proxies now keep new proxies in ascending port order across refreshes. Sorting by creation time or name is also available. Updated dropdowns, circular region flags and port suffixes, and corrected several region matches.
- When a port is open but the exit request fails, the manager now distinguishes common connection, name resolution and timeout errors.

## [1.6.5] - 2026-12-16

- Disconnecting while MuMu or the bridge is offline stops automatic reconnection immediately. Once the device returns, the manager checks the Android proxy and ADB tunnel before reporting it as disconnected.
- Queue a connection during cleanup, change the selected pool, or cancel the request. The last choice survives manager restarts. Fixed a false proxy conflict after MuMu restarts with the proxy disabled.
- Managed Docker users on Windows can install the login watcher once using the README instructions. It starts the ADB bridge when the manager is ready and restarts it after an unexpected exit. Updating the container alone does not install the Windows startup shortcut.

## [1.6.4] - 2026-12-15

- Preview and repair stale node bindings in My Proxies after a subscription refresh. Only unique, exact name matches in the original subscription qualify. Pool order and port settings stay intact. The preview explains missing or ambiguous matches.
- Use the pencil next to a proxy to rename it in this browser. MuMu and browser access lists show proxy names, ports, nodes and warnings.
- Disconnecting MuMu checks the Android proxy and ADB tunnel. The manager flags incomplete cleanup and retries automatically. On managed Windows Docker installations, the start and open scripts launch the bridge when configured.

## [1.6.3] - 2026-12-14

- Device access now has separate MuMu and Browser tabs. Configure the Roxy API port and key under Device access → Browser. You can open the settings from the proxy editor and reload them without losing your draft. For regular browsers, select a proxy and copy its address for manual setup.
- The update dialog shows the running version and the latest stable release separately. The release notes link includes its version. Local builds ahead of the latest release now show that no update is needed. Success notices only appear for the running version and expire after 10 minutes.

## [1.6.2] - 2026-12-14

- Docker Desktop users on Windows can enable the local ADB bridge as described in the README. The Devices page can then discover MuMu and Android devices, connect them to HTTP or Mixed proxy pools, verify the exit IP, and restore the previous proxy settings. Only apps that honor the Android system proxy use this connection.

## [1.6.1] - 2026-12-14

- Fixed proxy connections failing when node hosts require provider-specific TCP DNS rules. The embedded core reads matching rules from saved subscriptions and preserves existing port assignments without requiring reimport.

## [1.6.0] - 2026-12-14

### From subscription to working proxy

- The home page guides you through importing a subscription, creating a proxy and copying its address. Select one node for a fixed route or several for automatic failover. Ports are assigned automatically, with protocol and routing options under advanced settings.
- Test the listener and outbound connection together in My Proxies. New proxies default to testing after save, which contacts an external IP lookup service through the proxy. Clear the checkbox to opt out. Mixed ports offer both HTTP and SOCKS5 addresses.
- Five main navigation items keep common actions in reach. Monitoring and activity logs are under advanced tools. The interface adapts to narrow screens and supports light, dark and system themes.
- Windows launchers retain the managed Docker startup flow and also support portable installations. Installations with in-app updates enabled can upgrade directly from v1.4.1 through v1.5.1.

## [1.5.1] - 2026-12-14

### In-app updates

- Standard portable packages and Docker deployments started with `npm run docker:up` can install and restart from the version dialog. The updater backs up data and verifies the new version, storage and listeners after restart.
- Direct updates from v1.4.1 and v1.5.0 are supported. If an older Docker installation can only check for updates, run `npm run updates:setup-docker` once in the original directory and refresh the page. Only the updater needs Docker socket access.
- Starting a managed deployment with `npm run docker:up` retains the selected version. Release preparation now includes the preceding stable version by default.

## [1.5.0] - 2026-12-12

### Port management and interface

- Index nodes once per port list and reuse matched nodes when filtering. Uptime and check timestamps now update without recalculating the entire port list every second.
- Cancel a pending catalog request on refresh so stale results cannot overwrite new configuration. Signing out clears the workspace.

### Service reliability

- Concurrent starts share a single service instance. Failed startup releases open databases, and the service can restart in the same process after shutdown.
- Serialize maintenance transitions so subscription refresh, observability and device monitoring finish stopping before they resume.

### Upgrading

- Direct web updates support v1.4.1 as the source version. For older installations, follow the upgrade guide to update to v1.4.1 first.
- The database schema, API v1 and deployment methods are unchanged.

## [1.4.1] - 2026-12-10

### Maintenance

- Update Express to 5.3.0 while preserving existing dependency security fixes.
- Update container Node.js base images to 26.14.0 and the updater's Docker CLI to 29.10.1.

### Verification and upgrades

- Add updater image builds and Docker / Compose executable checks.
- Verify direct portable upgrades from v1.4.0 to v1.4.1, with automatic rollback and data preservation after installation or new-version verification failures.

## [1.4.0] - 2026-12-10

### Added

- Add lightweight MuMu / Android proxy access without an APK: discover ADB and devices, merge duplicate aliases for one instance, connect to an HTTP / Mixed pool in one click, and verify the exit from Android.
- Maintain selected ADB reverse tunnels automatically, restore the previous proxy on disconnect, defer offline cleanup, and rediscover devices after moving the portable directory. Preserve manually changed proxies and other tools' mappings.

### Scope

- Lightweight access covers applications that honor the Android HTTP / HTTPS system proxy. It does not guarantee coverage for games, UDP, DNS, or all device traffic, and does not provide a kill switch. Session-rotation pools and direct host ADB control from containers are not supported.

### Fixed

- Refresh compatible server dependencies to resolve reported dependency vulnerabilities.
- Create, validate and extract Windows portable ZIPs with the system .NET ZIP implementation to avoid runner tar crashes and Unicode filename failures, with checks for unsafe paths, links and duplicate names.

## [1.3.1] - 2026-09-08

### Added

- Added a GitHub web release-preparation workflow: select a version increment to synchronize version files and bilingual notes, open a release PR and dispatch CI. After human review and merge, it tags the exact merged revision and starts the existing signed multi-platform release pipeline, with an explicit upgrade-source selection.

- A managed-embedded-Mihomo session-rotation strategy. Starting selects a healthy node different from the previous run, pins it for the session, and ending blocks the port and drains existing connections. State survives application/core restarts, while interrupted transitions require explicit recovery.
- Roxy local-API integration in System Settings, including team/project/window discovery, encrypted API-key storage, proxy synchronization, and one-click launch, close monitoring, and session completion from a port card.
- Proxy-session query/start/end operations in the automation API, `ports session/start/end` and browser-launch configuration in the CLI, plus regular-browser integration through an independent process lifecycle.

### Fixed

- The update dialog now explicitly reports when the installed release is current, exposes release notes as a visible button, and no longer implies the release is current when the latest version could not be confirmed.

### Improved

- System Settings is organized into General, Browser integrations, Automation, Data safety, and System sections. The proxy-port page also has an explicit server-state reload action.

## [1.3.0] - 2026-09-03

### Added

- Version controls in the sidebar and Settings, with new-release tips, release notes, reminders and an ignore option. Automatic checks can be disabled and never install updates automatically.
- After administrator confirmation, an independent updater downloads and verifies the release, backs up complete data, installs it and restarts the service. The page reconnects and confirms the running version before reporting success.
- Support for standard portable bundles and Docker Compose installations enrolled with the updater, preserving login sessions, subscriptions, port pools, account keys, settings and runtime data.
- Cancellation before installation, consistent program/data rollback on installation or verification failure, and local recovery commands for interrupted updates.
- Ed25519-signed release manifests binding archive checksums, source revision, and application/core image digests.

### Fixed

- Configured ports remain visible when subscription nodes disappear, with warnings for complete or partial node loss. Users can filter affected ports and inspect or remove unavailable nodes while editing; existing port configuration is preserved until saved.
- Updated the transitive `qs` dependency from 6.15.3 to 6.16.0, addressing upstream denial-of-service issues in query parsing and serialization.

### Improved

- Pushing a `v*` version tag automatically runs validation, six-platform portable builds, dual-architecture container tests, GHCR publication and Release publication. Manual runs still default to drafts; tag deletions are skipped and public versions remain protected against overwrites.
- Browser titles reflect login state and the active page. Updated the README banner, download navigation and shell-specific command examples.
- The Docker development update command preserves updater enrollment and data volumes, and refuses recreation while a web update is pending.
- Chinese and English instructions for upgrades, initial enrollment and recovery. Existing users must manually install a version with the updater once before future web updates are available.

## [1.2.0] - 2026-09-03

### Added

- Live node health, cancellable batch latency tests, port verification history, 24-hour success rates and hourly failure trends.
- Opt-in background probes with concurrency, frequency and capacity limits; persistent history and settings.
- Versioned `/api/v1` and an 18-operation OpenAPI contract, with expiring and revocable scoped API tokens.
- `ppm doctor / backup / restore / ports list / subscriptions refresh` automation commands, credential files, JSON output and explicit exit codes.
- Configuration diffs, missing-node checks, 10-minute signed plans and explicit restore application in the UI and API; stale plans are rejected after configuration changes.

### Fixed

- Subscription import, edits, refresh and deletion commit only after Mihomo confirms reload. Failure restores previous snapshots, nodes and core configuration, records the error, and prevents invalid subscriptions from affecting later port operations.
- YAML parse errors return only codes and positions; UUID/private-key redaction is expanded, and historical audit records are redacted again on read.
- Diagnostics detect enabled but stopped schedulers, distinguishing no scheduled work from intentional pauses during backup/restore.

### Improved

- Windows portable bundles add double-click Start Manager / Open Dashboard / Stop Manager launchers and bilingual getting-started notes. Windows retain first-start credentials and errors; repeated background starts reuse a healthy instance, and startup failures point to log paths.
- The Windows CLI moves to `bin/ppm.cmd`; the root no longer ships the old entry point or Unix script. Update existing automation paths; data location is unchanged. Linux/macOS continue using `./ppm`.
- Release is manual-only. New version-tag pushes no longer trigger duplicate draft builds; Draft remains the default and public release requires explicit confirmation.
- Updated both READMEs and completed Chinese/English deployment, observability, automation, release, contribution, security, architecture, changelog and third-party guides with navigation.
- Portable bundles include all bilingual guides, the license and README image; regression checks cover documentation links, version consistency and API listings.

## [1.1.0] - 2026-09-02

### Added

- Independent M2 acceptance verifying six-platform signatures/SBOMs and pulling dual-architecture images by digest from an isolated GHCR package without creating a Release.
- At this version, tag pushes defaulted to Draft; official image pushes and public Releases required explicit manual confirmation.
- Six-platform portable release engineering, including Windows ARM64, per-archive CycloneDX SBOMs, metadata checksums and SBOM attestations.
- Final-archive tests for first startup, authentication, Mihomo health, graceful stop and restart with data isolated from user configuration.
- GHCR Linux amd64/arm64 images, dual-architecture container smoke tests, BuildKit SBOM/provenance, tag overwrite protection and digest-pinned deployment instructions.
- Source revision, UTC build time, target architecture and Node/Mihomo versions in Settings; `--no-open` for portable startup.
- Passphrase-encrypted configuration backup, restore validation and rollback on failure, excluding sessions and audit logs.
- Persistent server-side audit events, result filtering, retention settings and redaction before writes.
- Database, scheduler, Mihomo, port-configuration and storage diagnostics, with redacted exports.
- Browser security headers, same-origin mutation checks and bounded failed-login records.
- Release metadata validation, note extraction, artifact smoke tests and support for publishing historical tags.

### Improved

- Diagnostics, backup/restore and version information consolidated in System Settings; operation history now uses persistent server-side data.
- Application versions included in portable filenames for downloading, verification and archiving.

### Fixed

- Windows Git Bash could select GNU tar and interpret a drive letter as a remote host. Packaging, core extraction and verification now use the system archive tool.
- Recovery locks cover case/trailing-slash route variants and remain held until the operation completes, including after client disconnection.
- Backup export/import size limits are aligned with space reserved for encryption; oversized exports are rejected.
- Mihomo Windows ZIP archives are no longer mistaken for extracted executables when packaging.

## [1.0.0] - 2026-09-02

### Added

- Transactional versioned migrations for subscription/session databases, with automatic pre-upgrade rollback backups.
- Request IDs and consistent redacted API errors for all HTTP requests.
- Regression tests for migrations, errors and sensitive-data redaction.
- Self-contained Windows/Linux/macOS bundles with Node.js, the web UI and pinned Mihomo.
- Cross-platform `ppm start/stop/status/open` commands with foreground/background modes.
- Mihomo download manifests, SHA256 verification and a multi-platform GitHub Actions matrix.

### Improved

- Authentication, subscription, port and system routes split from the server entrypoint; extracted browser API client, state hooks and loosely coupled page components.
- Explicit runtime startup and graceful shutdown of the management service.
- Separate portable data, logs, runtime-state and core directories; loopback-only local ports by default.

## [0.1.1] - 2026-09-01

### Added

- HTTP and SOCKS5 copy buttons in the proxy-port list for complete proxy URLs.
- `docker:update` and `docker:watch` for reliable local container updates and continuous rebuilds.

### Improved

- Consistent subscription, listener and port-configuration wording in the UI and bilingual documentation.
- Removed specific subscription brands and node names from public source/tests.

## [0.1.0] - 2026-09-01

First public version, scoped to a single-machine local proxy pool.

### Added

- Native subscription database with URL/Mihomo/Clash YAML import, refresh and failure fallback.
- HTTP, SOCKS5 and Mixed local port pools.
- Manual, failover, lowest-latency, consistent-hashing and round-robin strategies.
- Listener checks and multi-connection exit-distribution verification.
- Dedicated Mihomo core, hot reload and container persistence.
- Secure initialization and a dedicated administrator-password reset flow.
- Optional Clash Verge remote-subscription migration.
- Docker Compose deployment, automated tests, CI, Dependabot and community templates.

### Security boundaries

- Default binding is `127.0.0.1`; direct public proxy hosting is unsupported.
- `.env`, subscription databases and generated Mihomo configuration are treated as sensitive.
- The public repository excludes local subscriptions, node credentials, runtime databases, logs and test screenshots.
