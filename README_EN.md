<p align="center">
  <img src="assets/readme-hero.png" alt="Proxy Port Manager hand-drawn science-fiction banner: colorful data trails from satellite nodes converge at a central space station, then connect to a local terminal through one stable endpoint" width="100%" />
</p>

<h1 align="center">Proxy Port Manager</h1>

<p align="center">
  Turn multiple Mihomo / Clash nodes into one stable and observable local proxy port.
</p>

<p align="center">
  <a href="README.md">简体中文</a> · English
</p>

<p align="center">
  <a href="https://github.com/992640451/mihomo-local-proxy-pool/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/992640451/mihomo-local-proxy-pool/ci.yml?branch=main&style=flat-square" alt="CI" /></a>
  <a href="https://github.com/992640451/mihomo-local-proxy-pool/releases/latest"><img src="https://img.shields.io/github/v/release/992640451/mihomo-local-proxy-pool?style=flat-square" alt="Release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/992640451/mihomo-local-proxy-pool?style=flat-square" alt="MIT License" /></a>
  <a href="https://github.com/992640451/mihomo-local-proxy-pool/stargazers"><img src="https://img.shields.io/github/stars/992640451/mihomo-local-proxy-pool?style=flat-square" alt="GitHub Stars" /></a>
  <img src="https://img.shields.io/badge/scope-localhost-34d399?style=flat-square" alt="Localhost only" />
</p>

<p align="center">
  <a href="#3-minute-start"><strong>3-minute start</strong></a> ·
  <a href="#first-use"><strong>First use</strong></a> ·
  <a href="#connect-your-app"><strong>Connect an app</strong></a> ·
  <a href="#faq"><strong>FAQ</strong></a> ·
  <a href="https://github.com/992640451/mihomo-local-proxy-pool/releases"><strong>Downloads</strong></a> ·
  <a href="CHANGELOG_EN.md"><strong>Changelog</strong></a>
</p>

---

```text
Subscription nodes  ──►  127.0.0.1:17900  ──►  Browser / crawler / dev tool
                           fixed local entry
```

Your application only needs one local address. Proxy Port Manager and Mihomo handle node selection, failover, health checks, and round-robin routing.

## Why use it?

| One stable address | Automatic routing | Visible and verifiable |
| --- | --- | --- |
| Your app configuration stays unchanged when nodes change | Six strategies cover failover, connection rotation, and session pinning | Manage pools in a browser and verify listeners and exit distribution |

It is designed for local development, crawlers, automation tools, and applications that need a stable HTTP or SOCKS5 proxy entry.

> [!IMPORTANT]
> This project manages subscriptions you are authorized to use. It does not provide proxy nodes. It binds to `127.0.0.1` by default and is intended for a single-machine local proxy pool, not a public proxy service.

## 3-minute start

Choose a deployment for your environment.

- **Windows desktop (x64)** Download `ProxyPortManager-<version>-Setup.exe` from the [latest release](https://github.com/992640451/mihomo-local-proxy-pool/releases/latest). Requires Windows 10/11 and .NET Framework 4.8. Starting with 1.7.1, click the version in the lower left to check for updates, read release notes or enable background downloads. Confirming an update briefly interrupts proxies. Exiting the app stops the desktop proxies. Installation leaves Docker data untouched. See the [desktop guide in Chinese](https://github.com/992640451/mihomo-local-proxy-pool/blob/main/desktop/windows/m7/README.md).
- **Portable server bundles (recommended for beginners)** for Windows, Linux, and macOS. They include Node.js and Mihomo, open the existing web UI in a browser, and do not require Docker or Git.
- **Docker Compose (advanced deployment)** for development machines, NAS devices, and long-running hosts.

See [Releases](https://github.com/992640451/mihomo-local-proxy-pool/releases) for bundles and images, and the [changelog](CHANGELOG_EN.md) for version history. For a published release, follow the documentation included with that version; the source branch may contain features that have not been released yet.

### Windows: download, extract, double-click (recommended)

1. Open [Releases](https://github.com/992640451/mihomo-local-proxy-pool/releases) and download the portable asset whose name contains `windows-x64.zip`; choose `windows-arm64.zip` for an ARM PC. **Do not download `Source code`.**
2. Right-click the ZIP → **Extract All** into your own writable folder. Do not run from inside the ZIP or move individual launcher files.
3. Double-click **`启动管理器.cmd` (Start Manager)** and wait. On first start, save `管理账号` (username) and `管理密码` (password) in your password manager.
4. Your browser opens the dashboard. Sign in with those credentials. After saving the password, press any key to close the startup window; the service keeps running in the background.

The default dashboard URL is [http://127.0.0.1:4173](http://127.0.0.1:4173). If the browser does not open, visit the URL printed in the startup window.

Only three files are needed for everyday use (their filenames are Chinese):

| File | Double-click behavior |
| --- | --- |
| `启动管理器.cmd` — Start Manager | Start in the background and open the page, or reopen it if already healthy |
| `打开管理页面.cmd` — Open Dashboard | Open the running manager; prompt to start first if stopped |
| `停止管理器.cmd` — Stop Manager | Stop the manager and bundled Mihomo, keeping your data |

These are the only operation launchers at the Windows bundle root. The underlying CLI is kept in `bin`; you do not need to open it manually, but do not move or delete it.

Closing the browser or startup window **does not stop the proxy**. Start again after rebooting the PC; there is no auto-start. The password is printed only when first generated, never in background logs.

If your extracted bundle does not contain these launchers, follow the portable guide included with that bundle. Bundles with the launchers also include [START_HERE.txt](START_HERE.txt) ([简体中文](开始使用.txt)); double-click it in the extracted folder for a short guide. Command-line use is optional; see [advanced portable commands](PORTABLE.md#windows-command-line-advanced).

Portable state is stored in `data` at the extraction root, not inside `bin`. Stop the service and back up that directory before upgrading; do not overwrite it with the new bundle. See [Portable deployment](PORTABLE.md).

<details>
<summary><strong>Windows command line: PowerShell / CMD</strong></summary>

Open **PowerShell or Command Prompt (CMD)** in the extracted directory. These commands work in both shells; run individual commands as needed:

```bat
.\bin\ppm.cmd start --background
.\bin\ppm.cmd status
.\bin\ppm.cmd stop
```

To start without opening a browser, run `.\bin\ppm.cmd start --background --no-open`. Windows uses `bin\ppm.cmd`; `./ppm` below is the Linux / macOS entry point.

</details>

### Linux / macOS portable deployment

Download the `.tar.gz` for your system and architecture (x64 or arm64), extract it, and enter the directory in a terminal.

**Shell: Bash or Zsh on Linux / macOS.** The system's `/bin/sh` interprets `./ppm`; these commands cannot be pasted directly into Windows PowerShell or CMD. Run individual commands as needed:

```bash
./ppm start
# To run without automatically opening a browser:
./ppm start --background --no-open
./ppm status
./ppm stop
```

The default management URL is also `http://127.0.0.1:4173`. Even in background mode, the generated password is shown only once in the current terminal on first start. Save it immediately.

### Docker Compose (advanced deployment)

#### 1. Requirements

- Git
- Node.js 22 or newer
- Docker Desktop, or Docker Engine with Compose

On Windows, make sure Docker Desktop is using Linux containers.

#### 2. Install and start

**Shell: PowerShell / CMD / Bash / Zsh (the commands below work in all four).**

```text
git clone https://github.com/992640451/mihomo-local-proxy-pool.git
cd mihomo-local-proxy-pool
npm run init
npm run docker:up
```

`npm run docker:up` starts the dashboard, Mihomo and an independent updater. Only the updater mounts the Docker socket, which gives it control over host containers. Repeat this command to keep the version selected in the dashboard. Use `docker compose up -d --build` for check-only mode without socket access.

`npm run init` creates a machine-local `.env`, random secrets, and an administrator password. Save the password shown in your terminal; it is never committed to the repository.

#### 3. Open the dashboard

Visit [http://127.0.0.1:4173](http://127.0.0.1:4173) and sign in with the credentials printed during initialization.

Check that the service is ready. **Linux / macOS (Bash / Zsh):**

```bash
docker compose ps
curl http://127.0.0.1:4173/healthz
```

**Windows (PowerShell / CMD):**

```bat
docker compose ps
curl.exe http://127.0.0.1:4173/healthz
```

The management service is ready when the response contains `status: ok`.

## First use

1. On **Home (首页)** choose **Add subscription (添加订阅)**. Enter a subscription URL or paste Mihomo / Clash YAML, then select **Import (导入订阅)**.
2. Select **New proxy (新建代理)**. Choose one node for a fixed route or several for automatic failover. The first free port starting at `17900` and the `Mixed` protocol are selected by default. Open **Advanced settings (高级设置)** to change the port, protocol, strategy or browser-local name.
3. Choose **Create proxy (创建代理)**. The optional check after saving is enabled by default. It tests the listener and contacts an external exit lookup service through the proxy. You can also run **Test connection (测试连接)** later under **My proxies (我的代理)**.
4. Once connected, choose **Copy address (复制地址)** and paste the address into your application. Mixed copies the HTTP address by default. Use the adjacent arrow for SOCKS5.

Test node latency under **订阅与节点 → 节点列表**. View verification history or enable scheduled checks under **高级工具 → 运行监控**.

Home and My proxies sort by ascending port by default. You can also sort by creation time, name or descending port. The browser remembers your choice. The two digits next to the flag are the end of the port number. Flags indicate regions inferred from node labels. Mixed pools follow the session or active node and show a globe when the region is unknown. Use the connection test to check the actual exit.

For connection-based rotation, select at least two nodes and choose **Connection round robin**. Rotation applies to new connections; an established TCP connection does not move between nodes.

### Import from a supported third-party proxy client

Under **Add subscription → 第三方代理软件**, choose **获取当前订阅**. Select a profile if prompted, review the preview, then import or copy its URL. The selection expires in five minutes. Keep URLs private because they contain access tokens. If your token changes, use **重新获取地址** on the existing subscription.

Windows detects the current user's database under `%APPDATA%` or `%LOCALAPPDATA%`. Managed Docker mounts only the detected database read-only. To override the path, set `PPM_ZIYOUMAO_DB` in the local `.env` to an absolute path to `database.sqlite`, or use `off` to disable detection. Restart the manager and bridge after changes. You can also select a database of up to 4 MB for temporary parsing on a trusted server.

Entry observation is opt-in. In **订阅管理 → 测速计划与脚本**, download the script for the currently bound nodes, import and apply it in the disconnected client, then enable **入口 IP 观察**. Keep the client running. It can stay minimized. Preserve any existing custom override. A plan change may require importing the new script. Disabling collection does not stop the client's periodic network requests. Remove the override to stop those requests.

Windows uses the current user's profile. Docker uses the Windows bridge described below. Update the host project files and restart the bridge when upgrading. An uploaded database alone cannot provide live observations. The collector skips ambiguous timings and requires repeated public IPv4 observations before checking a TCP Trojan candidate twice in a disposable core. Records are isolated by device, network, account and node in `entry-observations.json`. Only masked results are shown. The previous automatic switching task stays off. Existing mappings remain in use.

## Connect your app

Assume you created a Mixed listener on port `17900`:

### Command line

**Linux / macOS (Bash / Zsh):**

```bash
# HTTP / HTTPS
curl --proxy http://127.0.0.1:17900 https://api.ipify.org

# SOCKS5 with remote DNS resolution
curl --proxy socks5h://127.0.0.1:17900 https://api.ipify.org
```

**Windows (PowerShell / CMD):** The first command tests HTTP / HTTPS; the second tests SOCKS5 with remote DNS resolution.

```bat
curl.exe --proxy http://127.0.0.1:17900 https://api.ipify.org
curl.exe --proxy socks5h://127.0.0.1:17900 https://api.ipify.org
```

Use `curl.exe` explicitly on Windows so Windows PowerShell does not resolve `curl` to its `Invoke-WebRequest` alias.

### Environment variables

These are variable names and values to enter in your application's environment variable settings, not commands to paste directly into a terminal:

```text
HTTP_PROXY=http://127.0.0.1:17900
HTTPS_PROXY=http://127.0.0.1:17900
ALL_PROXY=socks5h://127.0.0.1:17900
```

Browsers, IDEs, downloaders, and crawlers usually accept the same settings: host `127.0.0.1` and the port you created.

## Verify round robin

1. Select at least two healthy nodes for the pool.
2. Choose **Connection round robin** and save.
3. Under **My proxies (我的代理)** choose **More (更多操作)**, then **Verify exit distribution (验证出口分布)** for eight requests.
4. The service opens eight independent connections and reports success rate, exit-IP distribution, and average latency.

Multiple exit IPs usually indicate that rotation is working. Different nodes may share the same public exit, so one unique IP does not always mean round robin failed. Check node health and Mihomo logs as well.

## Emulators and Android (portable service or Docker Desktop)

Windows hosts discover MuMu, Genymotion Desktop (QEMU) by UUID and BlueStacks 5 by Android ID. Enable the local Android debug bridge under Advanced in BlueStacks. Resolve conflicting IDs or ports before connecting. TUN requires a verified local emulator running Android 10 or newer. Linux and macOS hosts support lightweight access to authorized ADB devices. Update and restart the Windows bridge after upgrading Docker.

The portable service can use ADB directly. For Docker Desktop on Windows, use Node.js 22 or later in the project directory. Run `node scripts/adb-bridge.mjs --init` once to configure a private bridge key in the existing `.env`, then run `npm run docker:update`. The bridge listens on `127.0.0.1:45467` and supports host ports 17900–17999 and device ports 27900–27999.

For managed deployments run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/managed-adb-bridge.ps1 install` once, including when upgrading from a shortcut-only installation. If Windows denies task registration, run the command as administrator under the same account.

The Startup shortcut launches the watcher at sign-in. While you are signed in, the per-user scheduled task `PPM-ADB-Bridge-<user SID>` checks once a minute and asks Explorer to reopen that shortcut if the watcher has exited. The watcher checks every five seconds and launches the bridge when the manager is ready. The stop script closes the managed bridge while the watcher waits for the manager to return. See `.local/logs/adb-bridge.log` for startup and failure diagnostics. For temporary use run `node scripts/adb-bridge.mjs` manually.

While cleanup is pending, traffic may still use the proxy. **清理后接入** queues a pool for automatic connection after cleanup. Changing or cancelling the queued connection preserves cleanup. The manager checks the Android proxy and its ADB tunnel before showing **已断开** (Disconnected). To disable Docker access, disconnect first, wait for restoration, then run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/managed-adb-bridge.ps1 uninstall` with the same account and permissions used for installation. This removes the recovery task and Startup shortcut and stops the watcher and managed bridge. Stop any manually started bridge, remove `PPM_ADB_BRIDGE_TOKEN` from `.env` and run `npm run docker:update`.

Start the emulator, open **设备接入 → 模拟器** (Device access → Emulators), select a ready device and an enabled HTTP / Mixed pool, and click **一键接入** (Connect). A single device and pool are selected automatically. Physical devices require ADB debugging authorization. Use **断开并恢复原设置** to disconnect and restore the previous proxy; offline cleanup resumes when the device returns.

This lightweight mode needs no APK or root. It uses ADB reverse forwarding and the Android system HTTP proxy. Only applications that honor that proxy are covered. Games, native networking libraries, UDP and DNS may bypass it; this is neither full-device tunneling nor a kill switch. Verification sends one plain HTTP request from Android through the proxy to `ipwho.is`; it verifies that path, not every application's traffic.

**Emulator TUN mode on Windows** requires the [gateway and APKs](companion/README.md) on the bridge PC. When connecting a new emulator, the bridge installs missing companion apps via ADB and keeps compatible versions. Disconnect lightweight mode, select TUN and an enabled Mixed pool on ports 17900–17999, then connect and allow the Android VPN. The VPN suspends the HTTP proxy and captures ordinary app TCP, UDP and DNS over both IP families. Public IPv6 and UDP depend on the upstream. The VPN stays up on transport loss. Disconnect in the manager to restore the original settings. Force-stopping the APK, revoking VPN consent or rebooting may allow direct traffic.

The service discovers the running MuMu installation and ADB, merges duplicate device aliases, and maintains selected mappings. A clean manager shutdown restores the original setting; starting again reconnects enabled bindings. Manual proxy changes and other tools' mappings are preserved. Session-rotation pools and direct host ADB control from Docker are not supported in this mode.

To move computers, stop the old service and copy the complete portable directory, including `data` and its configuration keys. Start MuMu and the manager on the new host. Host IPs, ADB paths and emulator connection ports are rediscovered. New instances or regenerated device identities require a new selection. The web configuration export does not yet include device bindings; migrate the full portable directory.

## Rename a proxy or repair its node bindings

In **My proxies**, click the pencil next to a name to rename the proxy without reapplying the port configuration. Names are stored per port in this browser and appear in the device access selectors. Clear the name to restore the default.

When a subscription refresh changes node IDs, choose **修复同名节点** (Repair by name) next to the warning. Check the port, subscription and node names before confirming. The managed core replaces each match in place and reloads its configuration. The exit IP may change. The proxy name, port, protocol, strategy, node order and enabled state stay intact.

Only a single active node with the exact name in the original subscription qualifies. Missing or ambiguous matches, disabled subscriptions and duplicate targets retain their original bindings. Use **查看匹配结果** (View matches) to check why, then edit the proxy manually if necessary. End any active rotation session first. If the port or matches change after preview, review the new matches before retrying.

## Choose a strategy

| Strategy | Best for | Behavior |
| --- | --- | --- |
| Manual | Pinning one node | Always uses the selected node |
| Failover | Reliability | Tries backup nodes in order after a failure |
| Lowest latency | Speed | Selects a currently faster healthy node |
| Consistent hashing | Stable routing per target | Tries to keep the same target on the same node |
| Connection round robin | Spreading new connections | Assigns each new connection to the next healthy node |
| Session rotation | Keeping one node for an entire browser-profile run | Chooses a healthy node on start and rotates after the run ends |

Automatic strategies only use nodes that pass health checks. Session rotation requires the managed embedded Mihomo deployment; its port rejects traffic until a session starts, and an active session never changes nodes after a failure. The service rejects invalid pools, unpublished ports, or nodes removed by a subscription update and explains the reason. See [browser session rotation](docs/BROWSER_SESSIONS_EN.md) for the complete workflow.

## Core features

- Import subscription URLs or paste Mihomo / Clash YAML.
- The embedded core supports public TCP resolvers in enabled subscriptions' `dns.nameserver-policy` rules. Exact, `+.` and `*.` patterns apply only to matching node hosts. Hosts shared by multiple subscriptions and unrelated domains use system DNS. Import trusted subscriptions only. Provider resolvers receive queries for matching node hosts.
- Encrypted subscription storage with last-known-good fallback.
- HTTP, SOCKS5, and Mixed local port pools.
- Health checks, failed-node skipping, and Mihomo hot reload.
- Listener checks and multi-connection exit-distribution verification.
- Browser-profile session rotation that pins one node for a run and switches on the next start, with web-managed Roxy discovery/launch and a command-line launcher for regular browsers. See [browser session rotation](docs/BROWSER_SESSIONS_EN.md).
- Live node health, bounded batch latency tests, persistent port verification history, and 24-hour failure trends. Background probes are off by default; see the [observability guide](OBSERVABILITY_EN.md).
- Persistent sessions, subscriptions, and port-pool state.
- Passphrase-encrypted configuration backups with automatic rollback on restore failure.
- Persistent server-side audit events and redacted diagnostic exports.
- Scoped API tokens, a versioned API, OpenAPI, and automation commands; restore planning and explicit application. See [Automation API and CLI](AUTOMATION_EN.md).
- Optional migration from Clash Verge remote subscriptions.

## How it works

```text
Local application
   │ HTTP / SOCKS5
   ▼
127.0.0.1:17900 ──► Mihomo strategy group ──► healthy node ──► Internet
                              ▲
                              │ local Controller API
Browser ──► 127.0.0.1:4173 ───┘
```

Compose publishes `17891-17893` and `17900-17999` by default. If startup reports a port conflict, check the entire range.

## Common commands

These commands are for **Docker / source deployments**. Windows portable users can use the three double-click launchers above for everyday operations.

**Shell: PowerShell / Bash / Zsh (run individual commands from the source directory as needed).** CMD can run the commands too, but does not support `#` comments; skip those lines.

```bash
# Status
docker compose ps

# Logs
docker compose logs -f --tail=100

# Update
git pull --ff-only
npm run docker:update

# Stop the managed stack and keep its data
docker compose -f .local/updater/control/deployment.compose.json stop
```

Do not run `docker compose down -v` unless you intend to delete subscriptions, sessions, and port-pool data.

After changing local code, run `npm run docker:update`. It rebuilds and force-recreates only the management service, then waits for a passing health check. The Mihomo container and persistent data are preserved.

For development without the updater, keep this running in a separate terminal. **PowerShell / CMD / Bash / Zsh, from the source directory:**

```text
npm run docker:watch
```

Compose watches application source, server code, dependencies, and container configuration, and rebuilds the management service after relevant changes. Press `Ctrl+C` to stop watching; the running containers remain available.

### Reset the administrator password

**Shell: PowerShell / CMD / Bash / Zsh (from the source directory).**

```text
npm run init -- --reset-password
npm run docker:up
```

This resets only administrator credentials and preserves the subscription encryption key.

## Data and security

- `.env` contains machine-local secrets, is ignored by Git, and must not be shared.
- Subscription URLs, raw YAML, and sensitive node fields are encrypted with AES-256-GCM before being stored in SQLite.
- System Settings can download a passphrase-encrypted recovery package. Restore is a full replacement: resources missing from the package are deleted, so preview the plan first. The package excludes administrator credentials, login sessions, active proxy-use sessions, Roxy API keys/window bindings, API tokens, audit events, observation history and probe schedules, and does not change the target host's port mappings. End every proxy-use session before restore.
- Recovery payloads are limited to 24 MiB and encrypted files to 33 MiB. Oversized payloads are rejected during export so backups remain importable.
- Audit events are redacted before storage. Diagnostic exports exclude complete subscription URLs, node credentials, cookies, and controller secrets.
- Compose binds to `127.0.0.1` by default. Do not change it to `0.0.0.0` without additional authentication and network isolation.
- `proxy-session-data` stores subscriptions, login sessions, proxy-use sessions, browser integration configuration, API-token digests, audit events, observation history/settings, and pools; `proxy-mihomo-data` stores Mihomo runtime configuration.
- Management login does not authenticate proxy traffic. API secrets are shown only once; give each script the minimum scopes it needs and keep secrets out of command arguments, repositories, and logs.

Report security issues privately according to the [security policy](SECURITY_EN.md).

## Migrate from Clash Verge

New installations do not depend on Clash Verge. To import existing Clash Verge remote subscriptions, follow [DOCKER.md](DOCKER.md). Switch back to native subscription mode after migration.

## FAQ

<details>
<summary><strong>Windows double-click startup fails, or launcher files are missing</strong></summary>

Download a Windows portable ZIP containing the new launchers, not `Source code` or an older bundle. Extract everything; the folder must include `runtime`, `core`, `app` and `bin/ppm.cmd`. Avoid running Docker and portable instances, or multiple portable copies, on the same ports. The window keeps errors visible; detailed logs are in `data/logs/application.log` and `data/logs/mihomo.log`. See [portable troubleshooting](PORTABLE.md#windows-startup-troubleshooting).

</details>

<details>
<summary><strong>The proxy connects, but the exit does not change</strong></summary>

Round robin operates on new connections. Disable connection reuse or run separate `curl` processes, and confirm that at least two nodes pass health checks.

</details>

<details>
<summary><strong>The port is not listening</strong></summary>

For Docker, run `docker compose ps` and `docker compose logs mihomo-core`; confirm the port is published and unoccupied. For Windows portable bundles, first double-click Start Manager and confirm startup succeeds, then check `data/logs/mihomo.log` and the dashboard's port configuration. See [portable troubleshooting](PORTABLE.md#windows-startup-troubleshooting).

</details>

<details>
<summary><strong>Initialization says .env already exists</strong></summary>

This prevents accidental key replacement. An existing installation does not need initialization again. If you forgot the password, run `npm run init -- --reset-password`.

</details>

<details>
<summary><strong>Will rebuilding containers delete my data?</strong></summary>

No. Docker volumes persist by default. Data is preserved across `docker compose down` and image rebuilds unless you explicitly delete the volumes.

</details>

## Development

For in-page update notifications, administrator-triggered upgrades and automatic restart, use the version button at the bottom of the sidebar or Settings. See the [web update guide](docs/UPDATING_EN.md) / [简体中文](docs/UPDATING.md). Standard portable installations and `npm run docker:up` include the updater. For older Docker installations without a worker, run `npm run updates:setup-docker` once in the original directory.

**Shell: PowerShell / CMD / Bash / Zsh (from the source directory).**

```text
npm ci
npm test
npm run build
npm run dev
```

Development uses frontend port `4173` and API port `4180`; do not start it alongside a Docker or portable instance using those ports. Actual proxy features also require a configured Mihomo instance. For isolated UI checks after building, use `node tests/helpers/observability-preview.mjs --auth` with temporary data and a mock core; see the [automation guide](AUTOMATION_EN.md).

## Documentation

Existing filenames are preserved, and each guide links to its translation. English documentation does not imply an English UI: the management interface currently uses primarily Chinese labels.

| Topic | 简体中文 | English |
| --- | --- | --- |
| Docker deployment | [阅读](DOCKER_ZH.md) | [Read](DOCKER.md) |
| Portable deployment | [阅读](PORTABLE_ZH.md) | [Read](PORTABLE.md) |
| Observability | [阅读](OBSERVABILITY.md) | [Read](OBSERVABILITY_EN.md) |
| Browser session rotation and Roxy | [阅读](docs/BROWSER_SESSIONS.md) | [Read](docs/BROWSER_SESSIONS_EN.md) |
| Automation API and CLI | [阅读](AUTOMATION.md) | [Read](AUTOMATION_EN.md) |
| Releases and verification | [阅读](RELEASING.md) | [Read](RELEASING_EN.md) |
| Changelog | [阅读](CHANGELOG.md) | [Read](CHANGELOG_EN.md) |
| Contributing | [阅读](CONTRIBUTING.md) | [Read](CONTRIBUTING_EN.md) |
| Security policy | [阅读](SECURITY.md) | [Read](SECURITY_EN.md) |
| Architecture and evolution | [阅读](docs/ARCHITECTURE.md) | [Read](docs/ARCHITECTURE_EN.md) |
| Third-party notices | [阅读](THIRD_PARTY_NOTICES_ZH.md) | [Read](THIRD_PARTY_NOTICES.md) |

## Project status

This is an early release focused on a single-machine local proxy pool. Public proxy hosting, multi-tenancy, billing, and distributed scheduling are out of scope.

If this project helps you, consider giving it a Star so more people who need a local proxy pool can find it.

## License

[MIT License](LICENSE)
