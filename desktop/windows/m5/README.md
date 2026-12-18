# Windows M5 · MuMu 整机 VPN（内部测试历史）

当前正式版请使用 [Windows 桌面版](../m7/README.md)。

M5 1.7.0 为 M4 的兼容升级。保留原有安装身份、数据目录、开始菜单与桌面快捷方式名称，主窗口标题显示 Windows M5。Windows x64，需要 .NET Framework 4.8。平时只运行桌面程序和 Mihomo。每台接入整机模式的设备临时使用一个网关。没有新增 Windows 服务、自启动项或 Docker 依赖。

## 使用与切换

1. 已安装 M4 时，在「设置与自动化」选择同一发布密钥签发的 `ProxyPortManager-1.7.0.ppm`。升级会退出桌面应用并暂停桌面代理，升级前保留原版本与数据。全新安装使用 `ProxyPortManager-1.7.0-Setup.exe`。不要为了升级先卸载 M4。更新包内置签名校验，安装器没有 Windows Authenticode 证书。
2. 打开「设备接入」并刷新。已有 VPN 或无法确认 VPN 空闲时，不接管 MuMu。即使 Android 系统代理显示为空，也可能有正在运行的整机隧道。保留 Docker 正常使用期间不要断开它，也不要手动清除 ADB 映射。
3. 实际切换需安排可中断窗口。先在原管理端正常断开目标模拟器，确认 VPN、系统代理和旧转发已释放。在 M5 中选择「整机 VPN」和已启用的 Mixed 池。例如原 17903 对应桌面 29603。会话轮换池不能用于设备接入。轻量模式仍仅接入使用系统 HTTP 代理的应用。
4. 在「一键接入」确认后，按需安装或升级 PPM Network Lab 与 PPM Path Check。不会自动卸载用户软件。签名不一致时先核对安装来源。首次接入请在模拟器允许 VPN。授权等待上限 60 秒。仅支持由本机 MuMu 进程监听 ADB 的实例。
5. 「验证整机出口」经普通 Android 应用检查 HTTPS、TCP/TLS、双栈虚拟 DNS、STUN 和 UDPv4/v6。外部测试服务可见出口 IP。每个结果单独显示，未确认的协议不能视为通过。节点需支持相应协议。探针缺失时仍可建立 VPN。
6. 使用「断开并恢复」或退出桌面应用结束网关。设备离线时保留清理记录，重新上线后再打开应用完成恢复。回退时先确保没有待恢复的设备。若需回到 Docker，在 M5 完成断开后才在原管理端重新接入。

## 生命周期与隔离

- 桌面直接使用 ADB 服务器协议。已有共享 ADB 时不执行 adb.exe 的重启操作。私有 ADB 仍沿用桌面版按需启动和回收机制。
- 桌面网关只使用 29600–29699，原桥接程序仍使用 17900–17999。Go 的 desktop 构建使用当前用户私有命名管道，桌面侧核对网关 PID 后传输密钥。网关从创建时纳入独立 Job Object。断开、退出或桌面进程被强制结束会回收网关。用桌面主密钥加密保存 VPN 会话密钥。
- 接入前核对设备身份、系统代理、VPN 状态及代理池归属。仅清理本次设备和会话名对应的转发。已有其他会话时不停止外部 VPN。进程异常退出时，Android VPN 可能保持运行并暂停联网，需重新打开桌面版清理。VPN 被关闭或模拟器重启期间可能直连。
- 运行期间发现 ADB 断开或网关失效，会为仍匹配的会话重建通道。相同开机周期内不会自动重开用户已关闭的 VPN。检测到新开机周期且设备空闲时尝试一次重接。不会在重连时重装配套应用。

## 构建与测试

从仓库根目录运行。需要已有 M4 的构建环境、Go 1.26.12、网关依赖和与设备签名兼容的两份 APK。APK 使用 `companion/build.ps1` 和其 `-PathCheck` 参数生成。运行中的 Docker 部署共用 .local 下的已有 APK，桌面打包仅从该位置读取。无需重建正在使用的 Docker 网关。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m3/build.ps1 -M5 -Version 1.7.0
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m4/compile.ps1 -M5 -Checks -Payload "$PWD\.artifacts\windows-m5\check-payload"
node desktop/windows/m5/tests/gateway.mjs .artifacts/windows-m5/build/payload
node desktop/windows/m5/tests/scan.mjs
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m5/tests/release.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m3/build.ps1 -M5 -TestBuild -Version 0.1.0
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m3/build.ps1 -M5 -TestBuild -Version 0.2.0 -ReusePayload
node desktop/windows/m3/verify.mjs --m5
```

在 `companion/gateway` 下执行 `go test ./...` 和 `go test -tags desktop ./...`。测试网关需要空闲的 29689 TCP/UDP，隔离 WPF 验收使用 29881 控制端口。真实 M5 仍使用 29781。设备只读扫描在检测到 MuMu 已有 VPN 时可用 `--expect-busy` 断言冲突保护。测试输出和版本包位于 `.artifacts/windows-m5`。
