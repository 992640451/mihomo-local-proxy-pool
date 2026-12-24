<p align="center">
  <img src="assets/readme-hero.png" alt="Proxy Port Manager 手绘科幻横幅：多个卫星节点的彩色数据航线汇入中央空间站，再通过一个稳定入口连接本地终端" width="100%" />
</p>

<h1 align="center">Proxy Port Manager</h1>

<p align="center">
  把多个 Mihomo / Clash 节点，变成一个稳定、可观察的本地代理端口。
</p>

<p align="center">
  简体中文 · <a href="README_EN.md">English</a>
</p>

<p align="center">
  <a href="https://github.com/992640451/mihomo-local-proxy-pool/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/992640451/mihomo-local-proxy-pool/ci.yml?branch=main&style=flat-square" alt="CI" /></a>
  <a href="https://github.com/992640451/mihomo-local-proxy-pool/releases/latest"><img src="https://img.shields.io/github/v/release/992640451/mihomo-local-proxy-pool?style=flat-square" alt="Release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/992640451/mihomo-local-proxy-pool?style=flat-square" alt="MIT License" /></a>
  <a href="https://github.com/992640451/mihomo-local-proxy-pool/stargazers"><img src="https://img.shields.io/github/stars/992640451/mihomo-local-proxy-pool?style=flat-square" alt="GitHub Stars" /></a>
  <img src="https://img.shields.io/badge/scope-localhost-34d399?style=flat-square" alt="Localhost only" />
</p>

<p align="center">
  <a href="#3-分钟启动"><strong>3 分钟启动</strong></a> ·
  <a href="#第一次使用"><strong>第一次使用</strong></a> ·
  <a href="#如何让应用使用代理"><strong>接入应用</strong></a> ·
  <a href="#常见问题"><strong>常见问题</strong></a> ·
  <a href="https://github.com/992640451/mihomo-local-proxy-pool/releases"><strong>下载版本</strong></a> ·
  <a href="CHANGELOG.md"><strong>变更记录</strong></a>
</p>

---

```text
多个订阅节点  ──►  127.0.0.1:17900  ──►  浏览器 / 爬虫 / 开发工具
                    固定本地入口
```

你的应用只需要记住一个本地端口。节点选择、故障切换、健康检查和轮询都由 Proxy Port Manager 与 Mihomo 完成。

## 为什么使用它

| 固定入口 | 自动调度 | 看得见、可验证 |
| --- | --- | --- |
| 节点变化时，应用里的代理地址不用改 | 支持故障切换、连接轮询和会话固定等 6 种策略 | 浏览器管理端口池，一键检测监听与出口分布 |

适合本地开发、爬虫、自动化工具或任何需要稳定 HTTP / SOCKS5 代理入口的应用。

> [!IMPORTANT]
> 本项目只管理你有权使用的订阅，不提供代理节点。默认仅监听 `127.0.0.1`，定位是单机、本地代理池，不是公网代理服务。

## 3 分钟启动

根据使用环境选择一种部署方式。

- **Windows 桌面版（x64）** 在 [最新发布页](https://github.com/992640451/mihomo-local-proxy-pool/releases/latest) 下载 `ProxyPortManager-版本号-Setup.exe`。Windows 10/11 需要 .NET Framework 4.8。从 1.7.1 起可点击左下角版本号检查更新、查看更新内容并开启后台下载。确认安装时桌面代理会短暂中断。退出桌面程序会停止桌面代理。安装不会自动迁移 Docker 数据。详见 [桌面版指南](https://github.com/992640451/mihomo-local-proxy-pool/blob/main/desktop/windows/m7/README.md)。
- **便携服务包（新手推荐）**：适合 Windows、Linux 和 macOS，不需要安装 Docker、Git 或系统级 Node.js；启动后使用浏览器管理。
- **Docker Compose（进阶部署）**：适合已有 Docker 的开发机、NAS 和长期运行环境。

安装包与镜像请查看 [Releases](https://github.com/992640451/mihomo-local-proxy-pool/releases)，版本变化见 [变更记录](CHANGELOG.md)。使用已发布版本时，请以对应版本附带的文档为准；源码分支可能包含尚未发布的功能。

### Windows：下载、解压、双击启动（推荐）

1. 打开 [Releases](https://github.com/992640451/mihomo-local-proxy-pool/releases)，在附件中下载文件名含 `windows-x64.zip` 的便携包；ARM 电脑选择 `windows-arm64.zip`。**不要下载 `Source code` 源码包。**
2. 右键 ZIP → **全部解压**，放到自己的可写目录。不要在压缩包里直接运行，也不要单独移动启动文件。
3. 双击 **`启动管理器.cmd`**，等待就绪。第一次会显示“管理账号”和“管理密码”，请立即保存到密码管理器。
4. 浏览器自动打开管理页面，使用刚才的账号和密码登录。保存密码后，按任意键关闭启动窗口即可，服务会继续在后台运行。

默认管理地址为 [http://127.0.0.1:4173](http://127.0.0.1:4173)。若浏览器未打开，使用启动窗口显示的地址手动访问。

日常只需记住三个文件：

| 文件 | 双击后的行为 |
| --- | --- |
| `启动管理器.cmd` | 后台启动并打开页面；已经正常运行时直接打开，不重复启动 |
| `打开管理页面.cmd` | 打开已运行的管理页面；未运行时提示先启动 |
| `停止管理器.cmd` | 停止管理器和内置 Mihomo，保留数据 |

Windows 包根目录只保留这三个操作入口；底层命令行入口收在 `bin` 文件夹内，不需要手动打开，但请勿移动或删除。

关闭浏览器或启动窗口**不会停止代理**；电脑重启后需要再次双击启动，没有开机自启。密码仅在首次生成时显示，不会写入后台日志。

如果解压后的包不包含这些双击入口，请参照该包附带的便携部署文档。包含双击入口的包可在解压目录内双击阅读 [开始使用.txt](开始使用.txt)（[English](START_HERE.txt)）。需要命令行操作时见 [便携部署文档](PORTABLE_ZH.md#windows-命令行进阶)。

便携版把订阅、密钥、会话和端口池保存在解压目录的 `data` 文件夹中。更新前先停止服务并备份该目录，不要用新包覆盖它。详细说明见 [便携部署文档](PORTABLE_ZH.md)。

<details>
<summary><strong>Windows 命令行：PowerShell / CMD</strong></summary>

在解压目录打开 **PowerShell 或命令提示符（CMD）**，以下命令两者通用，请按需逐条执行：

```bat
.\bin\ppm.cmd start --background
.\bin\ppm.cmd status
.\bin\ppm.cmd stop
```

启动时无需自动打开浏览器，可执行 `.\bin\ppm.cmd start --background --no-open`。Windows 使用 `bin\ppm.cmd`；下方的 `./ppm` 是 Linux / macOS 入口。

</details>

### Linux / macOS 便携部署

下载对应系统与架构（x64 或 arm64）的 `.tar.gz`，解压后在终端进入目录。

**执行终端：Linux / macOS 的 Bash 或 Zsh。** `./ppm` 由系统的 `/bin/sh` 解释执行，不能直接复制到 Windows PowerShell 或 CMD。以下命令按需逐条执行：

```bash
./ppm start
# 无需自动打开浏览器时：
./ppm start --background --no-open
./ppm status
./ppm stop
```

默认管理地址同样为 `http://127.0.0.1:4173`。首次启动即使使用后台模式，管理密码也只在当前终端显示一次，请立即保存。

### Docker Compose（进阶部署）

#### 1. 准备环境

- Git
- Node.js 22 或更高版本
- Docker Desktop，或 Docker Engine + Compose

Windows 用户请确认 Docker Desktop 正在使用 Linux containers。

#### 2. 安装并启动

**执行终端：PowerShell / CMD / Bash / Zsh（以下命令通用）。**

```text
git clone https://github.com/992640451/mihomo-local-proxy-pool.git
cd mihomo-local-proxy-pool
npm run init
npm run docker:up
```

`npm run docker:up` 会启动管理器、Mihomo 和独立更新器。只有更新器挂载 Docker socket，具备控制宿主机容器的权限。以后用同一命令启动，保留网页更新选中的版本。如不授予此权限，可用 `docker compose up -d --build`，仅检查版本。

`npm run init` 会创建本机专用的 `.env`、随机密钥和管理员密码。请保存终端中显示的密码；密码不会写入仓库。

#### 3. 打开管理页面

访问 [http://127.0.0.1:4173](http://127.0.0.1:4173)，使用初始化时显示的账号和密码登录。

检查服务是否正常。**Linux / macOS（Bash / Zsh）：**

```bash
docker compose ps
curl http://127.0.0.1:4173/healthz
```

**Windows（PowerShell / CMD）：**

```bat
docker compose ps
curl.exe http://127.0.0.1:4173/healthz
```

看到 `status: ok` 即表示管理服务已经就绪。

## 第一次使用

1. 在 **首页** 点击 **添加订阅**，填写订阅链接或粘贴 Mihomo / Clash YAML，然后点击 **导入订阅**。
2. 点击 **新建代理**，选择一个节点即可固定使用，选择多个节点默认主备切换。端口从 `17900` 起自动分配，默认协议为 `Mixed`。展开 **高级设置** 可修改端口、协议、策略和仅保存在当前浏览器的名称。
3. 点击 **创建代理**。默认勾选的 **保存后测试连接** 会检查端口并通过代理请求外部出口查询服务，可取消勾选，稍后在 **我的代理** 中点击 **测试连接**。
4. 显示 **连接正常** 后点击 **复制地址**，粘贴到应用的代理设置。Mixed 默认复制 HTTP 地址，点旁边的箭头可选 SOCKS5。

在 **订阅与节点 → 节点列表** 测试节点请求延迟，在 **高级工具 → 运行监控** 查看验证历史或开启定时检测。

**首页** 和 **我的代理** 默认按端口从小到大排列。也可按创建时间、代理名称或端口降序排列，选择保存在当前浏览器。圆旗旁的两位数字是端口尾号。地区根据节点名称识别，多地区代理池优先显示当前会话或活动节点，无法确定时显示地球图标。实际出口以连接测试为准。

想使用按连接轮询时，选择至少两个节点，并把策略改成 **按连接轮询**。轮询只对新连接生效，已建立的 TCP 连接不会在节点之间迁移。

### 从第三方代理软件获取订阅

登录管理页面，在 **订阅管理 → 添加订阅 → 导入方式** 选择 **第三方代理软件**，点击 **获取当前订阅**。有多份配置时先选一份。预览成功后可直接导入，也可只复制地址。预览选择保留 5 分钟，过期后重新获取。完整链接含有个人令牌，请勿公开。

导入后按普通 URL 订阅的频率更新节点。切换账号或令牌变化时，点击原卡片上的 **重新获取地址**，核对预览后选择 **确认更新地址**。日常 **刷新** 只请求已保存的地址。

Windows 在当前用户的 `%APPDATA%` 和 `%LOCALAPPDATA%` 中查找第三方代理软件数据，无需指定安装盘。受管 Docker 部署通过 `npm run docker:up`、`npm run docker:update` 或 Windows 的启动管理器入口（需要 Node.js）重新检测路径，只将找到的 `database.sqlite` 只读挂载到管理器。可在本机 `.env` 中设置 `PPM_ZIYOUMAO_DB=E:/Profiles/ziyoumao/database.sqlite` 指定绝对路径，或设置为 `off` 关闭自动挂载，然后重新启动管理器。

自动检测读取的是运行管理服务的电脑。如果第三方代理软件在另一台设备上，或自动检测失败，请展开 **其他设备或自定义路径**，选择第三方代理软件的 `database.sqlite`（最大 4 MB）。文件会发到当前管理服务，临时解析后删除，仅在可信的本机或 HTTPS 服务上使用。

#### 入口 IP 观察

观察默认关闭。管理器沿用原有入口映射，停用原先的自动切换逻辑。即使正式代理检测失败，也不会替换入口、切换节点或重载内核。

1. 在「订阅管理」的第三方代理软件卡片展开「测速计划与脚本」。默认包含已启用代理绑定的兼容节点，可另选节点、调整频率并保存。不支持重名节点，同一远程端口最多 6 条线路，合计最多 24 个节点。
2. 下载脚本，在第三方代理软件中找到「功能 → 覆写脚本 → 管理脚本」，添加脚本并通过「外部获取 → 文件导入」保存和应用。若需要，先查看「我的 → 工具设置 → 进阶配置 → 脚本」。已有自定义覆写时请勿替换。应用脚本可能重启客户端内核，建议在客户端未连接时进行。
3. 保持客户端打开、未连接，可以最小化。开启「入口 IP 观察」。脚本只添加独立的单节点测速组，测速会消耗流量。变更监控节点或频率后，如果脚本版本不匹配，需重新导入。暂停观察只停止管理器采集与验证，停止客户端测速还需撤销脚本。
4. 在「候选入口」或「本地代理 → 更多操作 → 查看入口详情」查看脱敏结果。「检查并复验」只读取现有观测并复验一个符合条件的候选，不能主动触发客户端测速。

Windows 便携版读取当前用户数据。Docker 复用下方的 Windows 桥接，不需要连接 Android 设备。容器无需访问客户端脚本目录、Windows 进程或宿主网络命名空间。更换电脑时请在新电脑重新检测、导入和启用。上传数据库只能导入订阅，不能提供远程实时连接。

支持已适配的 TCP Trojan 节点及公网 IPv4。管理器每 5 秒读取采集结果，按远程端口和周期校准，至少需要连续三个周期的证据，跳过重叠或无法归属的连接。同一地址至少出现两次后，使用独立临时内核检查两次出口及地区。失败后自动复验至少间隔 5 分钟。每个节点最多 5 条记录，验证有效期 24 小时。设备、网络、账号及节点配置分别隔离。候选保存在数据目录的 `entry-observations.json`，不随配置导出，原 `entry-sync.json` 只用于保留已有映射。

从旧版升级受管 Docker 时，还需更新本机项目目录中的脚本并重启 Windows 桥接。只更新容器不会更新电脑端脚本。

在 **我的代理** 和首页的 **常用代理** 可按端口、创建时间或名称排序。默认按端口从小到大排列，浏览器记住排序选择。历史端口按最近一次删除后最早保留的成功配置记录补齐时间。缺少历史记录的端口在按时间排序时排在最后。

## 如何让应用使用代理

### 模拟器与 Android 接入（便携版或 Docker Desktop）

Windows 主机可自动识别 MuMu、Genymotion Desktop（QEMU）及 BlueStacks 5。BlueStacks 请在「设置 → 高级」开启本机 Android 调试桥。Genymotion 以实例 UUID 区分设备，BlueStacks 沿用 Android 绑定。若实例标识或端口冲突，先检查模拟器配置。整机模式要求已核验的本机实例和 Android 10 及以上。Linux、macOS 主机可通过已授权的 ADB 设备使用轻量模式。Docker 升级后请同步更新并重启 Windows 桥接程序。

便携版可直接使用。Windows Docker Desktop 从本地源码部署时，可在项目根目录用 Node.js 22.0 或更高版本启用桥接。

1. 确认已有项目 `.env`，运行 `node scripts/adb-bridge.mjs --init` 生成独立密钥。不要分享密钥或提交 `.env`。
2. 运行 `npm run docker:update`，等待受管部署健康检查通过。桥接仅允许项目默认的代理池端口 17900–17999，设备侧使用 27900–27999。
3. 在 Windows 运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/managed-adb-bridge.ps1 install`。已有旧版登录启动项的用户也需执行一次。若注册计划任务时提示拒绝访问，请用同一账户以管理员身份运行安装命令。

安装后，`PPM-ADB-Bridge.lnk` 负责登录启动。当前用户登录期间，计划任务 `PPM-ADB-Bridge-<用户 SID>` 每分钟检查一次守护进程，缺失时通过资源管理器重新打开该快捷方式。守护进程每 5 秒检查管理器和桥接，Docker 停止时等待，管理器恢复后自动启动桥接。可查看 `.local/logs/adb-bridge.log` 排查启停和异常。仅需临时使用时，可直接运行 `node scripts/adb-bridge.mjs` 并保持终端运行。桥接仅监听本机 `127.0.0.1:45467`，容器通过 `host.docker.internal` 访问。

停用桥接前，先在页面断开设备并确认原代理已恢复。运行 `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/managed-adb-bridge.ps1 uninstall` 移除计划任务和登录启动项，并停止守护程序和受管桥接。若提示拒绝访问，请使用安装时的账户和权限。手动运行的桥接需单独退出。要完全关闭容器接入，删除 `.env` 中的 `PPM_ADB_BRIDGE_TOKEN` 一行并重新运行 `npm run docker:update`。使用网页更新切换到未包含桥接代码的官方镜像后，需要从本地源码重新构建才能继续使用此功能。

**接入步骤**

1. 启动模拟器，再打开管理页面的 **设备接入 → 模拟器**。
2. 选择设备和已启用的 **HTTP / Mixed** 端口池；只有一个选项时自动选好。
3. 点击 **一键接入**，等待设备侧出口验证。首次使用真机需允许 ADB 调试。
4. 停用时点击 **断开并恢复原设置**。设备离线时会立即停止自动接入，待上线后再清理。清理完成前设备可能仍使用原代理。期间可以选择代理池并点击 **清理后接入**，也可以更换或取消排队的接入。取消后仍会清理原代理。

此轻量模式无需 APK 或 root，通过 ADB 反向通道设置 Android 系统 HTTP 代理。它只覆盖遵循系统代理的应用；部分游戏、原生网络库、UDP 和 DNS 查询可能绕过代理，不提供全流量接管或断线防直连。出口验证从 Android 经代理发起明文 HTTP 查询到 `ipwho.is`，用于验证设备通道，不代表所有应用均已走代理。

**模拟器整机模式（TUN）** 适用于 Windows 本机模拟器。先按[配套应用说明](companion/README.md)在桥接电脑准备网关和 APK。新接入时会通过 ADB 补装主应用和出口验证工具，已有可用版本会保留。断开轻量模式后，在「设备接入 → 模拟器」选择「整机 · TUN」和 Mixed 池（17900–17999），点击「一键接入」并允许 VPN。此模式暂停系统 HTTP 代理，通过 Android VPN 转发普通应用的 TCP、UDP 和 DNS。公网 IPv6、UDP 取决于节点。通道中断时保留 VPN，关闭管理器前如需恢复普通联网，请先点击「断开并恢复原设置」。强停 APK、撤销授权或重启时不保证阻止直连。

管理器自动定位运行中的 MuMu 安装与 ADB，合并同一实例的重复地址，并为轻量模式维护反向通道。轻量模式下管理器正常停止时恢复原代理设置，再次启动后重新接入。外部手动修改的代理或其他工具的反向映射不会被覆盖。设备接入暂不支持会话轮换端口池，Docker 容器不直接控制宿主机 ADB。

安装后，Windows 登录时守护程序会启动，每 5 秒检查一次管理器和桥接。即使 Docker 稍后才启动，也会在管理器就绪后自动拉起桥接。桥接进程意外退出后会自动重启。“停止管理器.cmd”同时关闭受管桥接，守护程序继续等待管理器启动。未安装守护程序时，“启动管理器.cmd”和“打开管理页面.cmd”仍可按需启动桥接。

换电脑时停止旧服务，复制完整便携目录（含 `data` 和配置密钥），在新电脑启动 MuMu 和管理器，即可重新发现设备。ADB 路径、电脑 IP 和设备连接端口无需手动迁移；新实例或重新生成设备标识后需重新选择接入。网页中的加密配置导出暂不包含设备接入记录，请使用完整便携目录迁移。

### 代理名称

在“我的代理”中点击名称旁的铅笔即可重命名，无需重新应用端口配置。名称按端口保存在当前浏览器，设备接入的代理池也会显示该名称。清空名称并保存可恢复默认名称。

### 订阅刷新后修复同名节点

订阅更新可能生成新的节点 ID。若出现“关联节点已失效”或“部分节点已失效”，在“我的代理”点击“修复同名节点”，核对订阅、节点名称和端口后确认。受管内置 Mihomo 会按原顺序替换匹配项并重载配置，出口 IP 可能变化。代理名称、策略、协议和启停状态保持不变。

只匹配原订阅 ID 下唯一、有效且名称完全相同的节点。订阅停用、重名、目标重复或缺少匹配时保留原绑定，可点击“查看匹配结果”了解原因，再手动修改代理。修复前请先结束正在使用的轮换会话。如果预览后订阅或端口发生变化，请重新核对匹配结果。

### 命令行

假设已经创建 Mixed 端口 `17900`：

**Linux / macOS（Bash / Zsh）：**

```bash
# HTTP / HTTPS
curl --proxy http://127.0.0.1:17900 https://api.ipify.org

# SOCKS5，并让代理端解析域名
curl --proxy socks5h://127.0.0.1:17900 https://api.ipify.org
```

**Windows（PowerShell / CMD）：** 第一条测试 HTTP / HTTPS，第二条测试 SOCKS5 并由代理端解析域名。

```bat
curl.exe --proxy http://127.0.0.1:17900 https://api.ipify.org
curl.exe --proxy socks5h://127.0.0.1:17900 https://api.ipify.org
```

Windows 显式使用 `curl.exe`，避免 Windows PowerShell 将 `curl` 识别为 `Invoke-WebRequest` 的别名。

### 环境变量

以下是需要配置的变量名和值，不是直接粘贴到终端执行的命令；请填入所用应用的环境变量设置：

```text
HTTP_PROXY=http://127.0.0.1:17900
HTTPS_PROXY=http://127.0.0.1:17900
ALL_PROXY=socks5h://127.0.0.1:17900
```

浏览器、IDE、下载器和爬虫通常也支持直接填写代理地址：主机使用 `127.0.0.1`，端口使用你创建的端口。

## 如何确认轮询生效

1. 为端口池选择至少两个健康节点。
2. 策略选择 **按连接轮询** 并保存。
3. 在 **我的代理** 中打开对应行的 **更多操作**，点击 **验证出口分布（8 次）**。
4. 系统会建立 8 个独立连接，并显示成功率、出口 IP 分布和平均延迟。

出现多个出口 IP，通常说明轮换已经生效。不同节点也可能共用同一公网出口，因此只有一个出口 IP 不一定代表轮询失败；请同时查看节点健康状态和 Mihomo 日志。

## 策略怎么选

| 策略 | 适合场景 | 行为 |
| --- | --- | --- |
| 手动选择 | 只想固定使用一个节点 | 始终使用指定节点 |
| 主备切换 | 稳定性优先 | 主节点失败后按顺序切换 |
| 延迟优选 | 速度优先 | 自动选择当前延迟较低的节点 |
| 稳定哈希 | 希望相同目标尽量走相同节点 | 按目标稳定分配节点 |
| 按连接轮询 | 希望新连接分散到多个节点 | 每个新连接依次使用不同健康节点 |
| 会话轮换 | 浏览器配置文件一次使用期间必须固定节点 | 开始时选择健康节点，结束后下次开始再切换 |

自动策略只使用通过健康检查的节点。会话轮换仅支持受管内置 Mihomo，未开始会话时端口拒绝流量；活跃会话即使节点故障也不会自动换点。节点不足、端口超出范围或订阅更新移除了节点时，服务会拒绝保存并说明原因。完整操作见 [会话轮换使用指南](docs/BROWSER_SESSIONS.md)。

## 核心功能

- 导入订阅 URL 或粘贴 Mihomo / Clash YAML。
- 内置核心支持已启用订阅的 `dns.nameserver-policy` 公网 TCP DNS 规则，按节点主机名匹配精确域名、`+.` 和 `*.`。多个订阅共用的主机名和其他域名沿用系统解析。只导入可信订阅，服务商的解析器会收到匹配节点的域名查询。
- 加密保存订阅，刷新失败时继续使用最后一个可用版本。
- 创建 HTTP、SOCKS5 或 Mixed 本地端口池。
- 健康检查、自动跳过故障节点和 Mihomo 热重载。
- 端口监听检测与多连接出口分布验证。
- 浏览器配置文件级会话轮换：一次使用固定节点，下次开始切换；支持网页绑定并一键启动 Roxy，也提供普通浏览器命令行启动器。参见 [会话轮换使用指南](docs/BROWSER_SESSIONS.md)。
- 节点实时健康与批量测速、端口验证历史、24 小时失败趋势；后台检测默认关闭。参见 [可观测性说明](OBSERVABILITY.md)。
- 会话、订阅和端口池持久化，容器重建后仍可恢复。
- 口令加密的配置备份与失败自动回滚。
- 持久化操作审计与脱敏系统诊断导出。
- 带作用域的 API 令牌、版本化 API、OpenAPI 和脚本命令；恢复预检与显式应用。参见 [自动化 API 与 CLI](AUTOMATION.md)。
- 可选迁移 Clash Verge 远程订阅。

## 它如何工作

```text
本机应用
   │ HTTP / SOCKS5
   ▼
127.0.0.1:17900 ──► Mihomo 策略组 ──► 健康节点 ──► 互联网
                           ▲
                           │ 本机 Controller API
浏览器 ──► 127.0.0.1:4173 ─┘
```

Compose 默认发布 `17891-17893` 和 `17900-17999`。如果启动时报端口占用，请检查整个范围。

## 常用命令

网页更新：登录后点击侧栏底部版本按钮或“系统设置 → 版本更新”。标准便携包和通过 `npm run docker:up` 启动的 Docker 安装可直接使用。旧版 Docker 缺少更新器时，在原目录运行一次 `npm run updates:setup-docker`，详见 [网页版本更新](docs/UPDATING.md) / [English](docs/UPDATING_EN.md)。更新会自动备份、重启并核验目标版本。

以下命令适用于 **Docker / 源码部署**，Windows 便携用户日常使用上面的三个双击入口即可。

**执行终端：PowerShell / Bash / Zsh（在源码目录按需执行）。** CMD 也能运行其中的命令，但不支持 `#` 注释，请跳过注释行。

```bash
# 查看状态
docker compose ps

# 查看日志
docker compose logs -f --tail=100

# 更新到最新代码
git pull --ff-only
npm run docker:update

# 停止受管部署，保留数据
docker compose -f .local/updater/control/deployment.compose.json stop
```

不要随意运行 `docker compose down -v`，它会删除订阅、会话和端口池数据。

本地修改代码后运行 `npm run docker:update`。该命令会重建并强制替换管理服务容器，等待健康检查通过后再结束，不会重建 Mihomo 容器，也不会删除持久化数据。

未接入更新器的源码环境需要持续开发时，可在单独终端运行。**PowerShell / CMD / Bash / Zsh 通用，在源码目录执行：**

```text
npm run docker:watch
```

Compose 会监听应用源码、服务端代码、依赖和容器配置的变化，并自动重建管理服务容器。结束监听可按 `Ctrl+C`，已启动的容器会继续运行。

### 忘记管理密码

**执行终端：PowerShell / CMD / Bash / Zsh（在源码目录执行）。**

```text
npm run init -- --reset-password
npm run docker:up
```

该命令只重置管理员凭据，不会更换订阅加密密钥。

## 数据与安全

- `.env` 包含本机密钥，已被 Git 忽略，请勿分享。
- 订阅 URL、原始 YAML 和节点敏感字段使用 AES-256-GCM 加密后写入 SQLite。
- “系统设置”可以下载口令加密恢复包；恢复是整体替换，包中没有的资源会被删除，必须先预检。恢复包不包含管理认证、登录会话、活动代理使用会话、Roxy API Key/窗口绑定、API 令牌、审计、检测历史或检测调度设置，也不修改目标机器的端口映射；恢复前必须结束所有代理使用会话。
- 恢复包原始数据上限为 24 MiB，加密文件上限为 33 MiB；超限时会拒绝导出，避免生成无法导入的备份。
- “操作记录”保存在服务端并在写入前脱敏；诊断导出不包含完整订阅 URL、节点凭据、Cookie 或控制器密钥。
- 默认 Compose 只绑定 `127.0.0.1`；不要在没有额外认证和网络隔离时改成 `0.0.0.0`。
- `proxy-session-data` 保存订阅、登录会话、代理使用会话、浏览器接入配置、API 令牌摘要、审计、检测历史/设置和端口池；`proxy-mihomo-data` 保存 Mihomo 运行配置。
- 管理登录不等同于代理端口认证。API 令牌只在创建时显示一次，应按脚本分配最小权限，不要放入命令参数、仓库或日志。

安全问题请按 [SECURITY.md](SECURITY.md) 私下报告。

## 从 Clash Verge 迁移

新安装不依赖 Clash Verge。如果需要导入 Clash Verge 的远程订阅，请阅读 [Docker 部署文档](DOCKER_ZH.md)。迁移完成后应切回默认的原生订阅模式。

## 常见问题

<details>
<summary><strong>Windows 双击启动失败，或找不到启动文件</strong></summary>

确认下载的是包含双击入口的 Windows 便携 ZIP，而不是 `Source code` 或旧版本；完整解压后应有 `runtime`、`core`、`app` 和 `bin/ppm.cmd`。不要同时运行 Docker 版或另一份便携版，以免端口冲突。窗口会保留错误信息，详细日志在 `data/logs/application.log` 和 `data/logs/mihomo.log`；更多排查见 [便携部署](PORTABLE_ZH.md#windows-启动排查)。

</details>

<details>
<summary><strong>代理端口可以连接，但出口没有变化</strong></summary>

轮询针对新连接。关闭连接复用，或使用多个独立 `curl` 进程测试；同时确认至少两个节点通过健康检查。

</details>

<details>
<summary><strong>端口没有监听</strong></summary>

Docker 用户运行 `docker compose ps` 和 `docker compose logs mihomo-core`，确认端口位于已发布范围且未被占用。Windows 便携用户先双击“启动管理器.cmd”确认启动成功，再查看 `data/logs/mihomo.log` 和页面中的端口配置；详见 [便携排查](PORTABLE_ZH.md#windows-启动排查)。

</details>

<details>
<summary><strong>初始化提示 .env 已存在</strong></summary>

这是防止误覆盖密钥的保护。已有安装不需要重新初始化；如果只是忘记密码，请使用 `npm run init -- --reset-password`。

</details>

<details>
<summary><strong>容器重建后数据会丢失吗？</strong></summary>

不会。默认使用 Docker volumes 持久化。除非你显式删除 volumes，否则 `docker compose down` 和重新构建镜像不会删除数据。

</details>

## 开发

**执行终端：PowerShell / CMD / Bash / Zsh（在源码目录执行）。**

```text
npm ci
npm test
npm run build
npm run dev
```

开发服务默认使用前端 `4173`、API `4180`；不要与同端口的 Docker / 便携实例同时启动。实际代理功能还需配置可用的 Mihomo。仅检查界面时可在构建后运行 `node tests/helpers/observability-preview.mjs --auth`，使用其隔离的临时数据与模拟核心，详见 [自动化指南](AUTOMATION.md)。

## 文档导航

保留已有文档文件名，每篇指南均提供对应语言链接。英文文档不代表管理界面已提供英文翻译；当前界面主要使用中文。

| 主题 | 简体中文 | English |
| --- | --- | --- |
| Docker 部署 | [阅读](DOCKER_ZH.md) | [Read](DOCKER.md) |
| 便携部署 | [阅读](PORTABLE_ZH.md) | [Read](PORTABLE.md) |
| 可观测性 | [阅读](OBSERVABILITY.md) | [Read](OBSERVABILITY_EN.md) |
| 浏览器会话轮换与 Roxy | [阅读](docs/BROWSER_SESSIONS.md) | [Read](docs/BROWSER_SESSIONS_EN.md) |
| 自动化 API 与 CLI | [阅读](AUTOMATION.md) | [Read](AUTOMATION_EN.md) |
| 发布流程与校验 | [阅读](RELEASING.md) | [Read](RELEASING_EN.md) |
| 变更记录 | [阅读](CHANGELOG.md) | [Read](CHANGELOG_EN.md) |
| 贡献指南 | [阅读](CONTRIBUTING.md) | [Read](CONTRIBUTING_EN.md) |
| 安全政策 | [阅读](SECURITY.md) | [Read](SECURITY_EN.md) |
| 架构与演进 | [阅读](docs/ARCHITECTURE.md) | [Read](docs/ARCHITECTURE_EN.md) |
| 第三方声明 | [阅读](THIRD_PARTY_NOTICES_ZH.md) | [Read](THIRD_PARTY_NOTICES.md) |

## 项目状态

当前是早期版本，专注单机、本地代理池。公网代理、多租户、计费和分布式调度不在当前范围内。

如果这个项目对你有帮助，欢迎点一个 Star，让更多需要本地代理池的人看到它。

## 许可证

[MIT License](LICENSE)
