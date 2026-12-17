# MuMu 整机代理与网络诊断

## 整机模式

桥接电脑上只需准备一次网关和两份 APK。若 `.local/companion` 已有 `ppm-gateway.exe`、`ppm-lab.apk` 和 `ppm-path-check.apk`，接入新模拟器无需重新构建。构建需要 Go 1.26.12 或更新版、JDK 17、Android SDK 35 和 Build Tools 35.0.0。保留本机调试签名 `.local/companion/lab-debug.jks`，以便后续覆盖升级。在仓库根目录运行以下命令。

```powershell
.\companion\build.ps1 -Gateway
.\companion\build.ps1
.\companion\build.ps1 -PathCheck
```

更新 Windows 桥接后重启桥接进程。桥接电脑需要 Node 22 和已授权的 MuMu ADB。使用 Docker 时，网关和 APK 都由 Windows 桥接读取。在「设备接入 → MuMu」选中目标实例，先断开原接入，再选「整机 · TUN」和已启用的 Mixed 池（17900–17999，禁用会话轮换），点击「一键接入」。请在模拟器上确认可能出现的安装提示和首次 VPN 授权。切换池或模式前先断开。

每次新接入都会检查应用版本和入口，通过 ADB 补装缺少的包，并对不具备整机功能的旧版 PPM Network Lab 尝试保留数据升级。不会自动卸载应用或降级。主应用安装失败会在改变代理设置前停止。PPM Path Check 仅供独立出口验证，安装失败会跳过验证并提示。轻量模式、后台重连和断开均不会触发安装。

1. Android 前台服务 `PoolVpn` 建立双栈默认路由，不设应用白名单。管理器在通道建立后暂停原 HTTP 代理，断开时先恢复它，再释放 VPN。原有 ADB reverse 通道无需改动。
2. 每个实例使用单独的 ADB forward、Android 本地套接字和 Windows 子进程。会话密钥随绑定保存在设备配置中，握手用双向 HMAC 校验。请保护设备配置和本机调试权限。网关通过 gVisor 处理 IP 包，TCP 经 SOCKS5 CONNECT，UDP 封装后发给同一 Mihomo Mixed 监听端口。池的节点与分流配置仍决定最终出口。
3. 虚拟 DNS 地址为 `198.18.0.2` 和 `fdad:7070:6d00::2`，查询经代理转到 `1.1.1.1:53`（TCP）。应用自行发出的 DNS、DoT 或 DoH 按普通 TCP/UDP 处理。虚拟 IPv6 DNS 能用只表示模拟器到网关之间可用 IPv6。公网 IPv6、UDP 和 QUIC 依赖上游，不能转发时没有直连回退。ICMP 等其他协议不会透传。Android VPN 范围以系统 UID 规则为准，当前 MuMu 排除了 root 和 ADB shell。
4. 电脑端通道断开时，VPN 保留路由，管理器定期检查并重连。已有连接可能需要应用重试。主动断开会恢复联网。强停配套应用、手动关闭 VPN、系统回收或重启期间可能直连。需要离线解除时，在 Android 系统设置断开此 VPN，并在管理器恢复后取消自动接入。
5. 「验证整机出口」从独立应用访问 ipinfo.io，分别显示默认 HTTPS 和原生 TCP/TLS 的国家码。另用 example.com 查询验证双栈虚拟 DNS、Google 公共 DNS 的 UDPv4/UDPv6，再向 Cloudflare STUN 发 UDP 请求。仅回传地区、VPN 标志和测试状态。未确认表示请求未成功或探针版本过旧。服务商可见出口 IP。检查命令为 `adb -s 127.0.0.1:16384 shell am instrument -w -r -e network full org.localprobe.pathcheck/.PathCheck`。

## P1 诊断原型

这是一个在 Windows 主机启动的 Android 网络诊断原型。它直接复用本仓库的 `AdbClient`、端口可用性检查和 `probeProxyEgress`。在「设备接入 → MuMu → 网络诊断」选择已经接入的代理池。网页保留原有轻量接入方式。

- 「检测直连」在同一台设备上用 Android shell 普通连接与已映射的 HTTP 代理分别访问 ipwho.is。HTTP 明文查询只用于对照，两条路径的公网 IP 只在主机内存中比较。相同出口不能证明整机代理已生效。
- 「运行 P1 自检」启动已安装的配套应用，执行 6 轮诊断，并在首轮完成后自动发起出口对照。需要运行本仓库的 Windows 桥接或本地服务。页面启动时等待授权 40 秒，测试时限 90 秒。检测过程中原有代理映射会保留。页面显示“管理器未接管”表示当前没有启用管理器的自动维护，手动设置的代理仍可能可用。

## 测量边界

可选的 PPM Path Check 使用独立于 PPM Network Lab 的 Android UID。它在后台通过系统默认 HTTPS 和普通 TCP 套接字上的 TLS 分别访问同一个固定地址 https://ipinfo.io/country 。只返回国家码和本应用所见的默认网络 VPN 标志，不记录公网 IP 或其他应用的流量。未安装时仍可单独执行 shell 对照。国家码相同不能证明网络路由相同。

| 通道 | 实际传输 | 能够证明的内容 |
| --- | --- | --- |
| Android TUN | 同一应用 UID 下的 IPv4、IPv6 默认路由。TCP 测试短连接，UDP 回显，系统解析器查询 `.invalid` | 应用套接字和虚拟网卡之间可双向通信 |
| 诊断通道 | ADB 反向映射到 Windows 本机临时端口，发送轮次和测试类型，确认后由本地测试程序生成合成响应 | 控制连接的连续性和重连时间 |
| 电脑端抽检 | 在部分轮次的 IPv4 TCP 测试中，电脑通过所选池向 ipwho.is 发起 HTTPS 查询 | 所选 HTTP 或 Mixed 池出口可达 |
| Android 抽检 | 如果原有 Android HTTP 代理和 ADB 映射正好指向所选池，应用直接经该 HTTP 代理向 ipinfo.io 发起 HTTPS 国家码查询 | Android 到代理池再到 HTTPS 服务的路径可用 |

测试程序不会将任意 IP 包送给代理池，其他应用不加入 VPN。合成请求只使用保留测试地址和固定载荷。TCP 短连接回复、UDP 回显及 DNS 应答均由 Android 端生成。HTTPS 抽检独立于 TUN 数据转发。即使所有检查通过，也不能说明全设备公网代理、上游 UDP、外部 DNS、IPv6 公网、长时间后台或断网保护已验证。

## 运行

使用 Windows、Node 22、JDK 17、Android 35 平台与构建工具、已授权的 MuMu ADB。仓库根目录执行下列命令。环境变量 `JAVA_HOME`、`ANDROID_HOME` 对应本机工具目录。也可以通过 `-JavaHome`、`-AndroidJar` 和 `-BuildTools` 指定路径。构建使用本机调试密钥，仅供测试。

```powershell
.\companion\build.ps1
.\companion\build.ps1 -PathCheck
adb devices
adb -s 127.0.0.1:16384 install -r .local\companion\ppm-path-check.apk
adb -s 127.0.0.1:16384 install -r .local\companion\ppm-lab.apk
node companion/run.mjs 127.0.0.1:16384 17903 60
node --test tests/companion.test.mjs
```

序列号和端口应与本机设备及已启用的 HTTP 或 Mixed 池一致。若 ADB 未在 PATH 中，请用完整路径执行安装命令，主机脚本支持 `PPM_ADB_PATH`。应用从桌面打开时只显示说明，诊断由脚本启动。首次连接需在 Android 授权，请保持诊断界面位于前台。测试结束自动关闭 VPN，保留结果界面。需要提前结束时，可在控制台按 Ctrl+C 或在设备上点击停止。

- 轮数为 2 至 180。每轮之间暂停约 900 毫秒。测试开始前等待双栈地址和路由就绪。
- 第 1 轮、每 10 轮及最后一轮查询代理出口。服务商会看到代理出口地址。报告只保留国家码、时间和状态。设备侧不满足既有映射条件时跳过手机 HTTPS 抽检，报告中 `deviceProbes` 为空。
- 至少 6 轮时，在三分之一及三分之二处各断开一次诊断 TCP 连接。不会重启代理池、切换节点或断开真实网络。恢复时间是主机从主动断开到重新收到同一检查请求的耗时。
- 结果在 `.local/companion/run-*.json`。每轮 `flags` 按 TCP4、TCP6、UDP4、UDP6、DNS 排列。轮耗时包含主机 HTTPS 等待时间，设备 HTTPS 时间单独列出。两项 HTTPS 的成功与否不并入合成流量计数。
- `complete` 表示收到了结束消息。还需核对各类检查、出口抽检和 `cleanup`。主机脚本对失败返回非零退出码。控制端未收到启动信号时最长等 240 秒，启动后连续 35 秒没有进度会退出并清理。
- 诊断映射使用设备本地端口 28079，已占用时拒绝覆盖。脚本不更改 Android HTTP 代理、原有反向映射或其他 VPN。主机进程被强制结束时无法保证执行清理，应检查设备状态。
