# Windows 原生桌面版 M4

## 安装与退出

1. 在 Windows 10/11 x64 上先退出 M2 或 M3。保留 Docker 正常运行。打开 `.artifacts\windows-m4\ProxyPortManager-1.6.6-Setup.exe`，选择「安装」。需要 .NET Framework 4.8 和 Windows 系统 SQLite。安装器没有 Windows Authenticode 证书，请核对可信来源的 SHA-256。
2. 在开始菜单打开 **Proxy Port Manager M4**。首次安装使用独立空配置。使用「订阅与节点」导入可信订阅或包含 proxies 的 YAML，使用「我的代理」创建代理池。日常操作见 [M1](../m1/README.md) 和 [M2](../m2/README.md)。
3. 最小化到托盘保持代理运行。关闭窗口或托盘退出会停止转发并尝试恢复设备。设备离线时保留恢复记录，下一次打开时继续检查。发现外部代理会保留原设置。
4. 在「设置与自动化」选择同一发布密钥签发的更高版本 M4 更新包，或回退到上次升级前的程序与数据。沿用 [M3 的备份与回退机制](../m3/README.md)，更新协议、目录和卸载登记独立。M3 不接受 M4 的更新包。卸载保留数据和历史副本，临时目录可能保留已退出的卸载器。

| 资源 | 位置 |
| --- | --- |
| 应用入口 | `%LOCALAPPDATA%\Programs\Proxy Port Manager M4\ProxyPortManager.exe` |
| 程序文件 | 入口旁的 `versions\<当前版本目录>\` |
| 数据和激活记录 | `%LOCALAPPDATA%\Proxy Port Manager M4\desktop-m4\` |
| 本机代理池 | 127.0.0.1 的 29600–29699 |
| 本机自动化 API | 29780，默认关闭 |
| Mihomo 控制器 | 29781，每次启动生成新密钥 |
| 私有 ADB | 29782，仅设备发现需要且无共享服务时使用 |

M2、M3 和 M4 共用桌面端口。安装或启动时发现冲突会中止。不会主动结束其他实例、接管 Docker 端口、导入生产数据或注册守护、开机启动、计划任务和更新服务。

## 进程与数据

- 安装入口完成启动后退出。常规运行时只有 WPF 主程序和 Mihomo。主程序通过 Windows Job Object 管理本次启动的内核，启动时核对控制器与启用端口的 PID。退出、强制结束时一起回收。
- C# 在主程序中处理订阅、策略、Android 恢复记录、浏览器会话、入口采样、API 和存储。桌面运行无需 Node.js。主动接入设备可能调用 MuMuManager 或启动独立 ADB。共享 ADB、模拟器和外部浏览器由各自应用管理。
- 入口观察默认关闭。仅在启用、目标有效且客户端配置匹配时读取 Windows TCP 表。候选验证会短暂启动一个隔离的 Mihomo，经代理访问 ipwho.is 两次，结束后回收。不会把观察地址写入现有代理池。候选目前仅存于本次会话，重新打开应用后重新采样。
- 在线订阅只允许公网 HTTP/HTTPS。单份最多 5 MiB、5000 个节点。为避免不受控的 YAML 展开，含别名的文档需要先展开。失败会保留现有节点。定时检测仅在应用运行时生效。
- 七个数据库使用 Windows SQLite。主密钥由当前用户 DPAPI 保护，订阅、浏览器密钥和迁移账号沿用 AES-GCM 格式。升级前请保留备份，不要手动修改激活记录。
- 只有用户主动确认「诊断与迁移」中的 Docker 演练时才调用 Docker，在线快照脚本在原容器内执行。冷备转换沿用 [M2 的参数](../m2/README.md)，调用当前版本目录中的 `stage.ps1`。它只创建候选目录。不会自动启用或切换，正式切换需单独安排停写和冷备。

## 命令行与自动化

在应用内启用 API 并创建最少所需权限的令牌。命令行工具位于当前版本目录，只连接 127.0.0.1 的 29780，不读取环境中的 Docker 目标地址。关闭应用后 API 离线。

```powershell
$base = "$env:LOCALAPPDATA\Programs\Proxy Port Manager M4"
$state = Get-Content "$env:LOCALAPPDATA\Proxy Port Manager M4\desktop-m4\activation.json" -Raw | ConvertFrom-Json
$cli = Join-Path $base "versions\$($state.Current.Id)\ppm.exe"
$env:PPM_API_TOKEN_FILE = "$env:LOCALAPPDATA\ppm-token.txt"
& $cli doctor
& $cli ports list
& $cli --help
```

支持 Bearer 令牌和 v1 路由。禁止携带 Origin 或 Cookie。配置导出和恢复需要两项写权限，口令可用 `PPM_BACKUP_PASSWORD_FILE` 指定。恢复先预检，预检计划十分钟后、配置变化后或重启后失效。应用过程中会同时校验端口范围和活动绑定。

## 开发与验收

从仓库根目录运行。构建机需有 Node.js 22+ 生成接口定义、提取容器演练协议和运行对照测试。首次构建会获取并核对固定摘要的 YamlDotNet、Newtonsoft.Json、BouncyCastle.Cryptography 与 Mihomo。产物位于 `.artifacts\windows-m4`。构建和验收期间请退出其他桌面阶段，保留 Docker 运行。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m3/build.ps1 -Native
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m3/build.ps1 -Native -TestBuild -Version 0.1.0
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m3/build.ps1 -Native -TestBuild -Version 0.2.0 -ReusePayload
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m4/compile.ps1 -Checks -Payload "$pwd\.artifacts\windows-m4\test-build\build\payload" -Publisher "$pwd\.artifacts\windows-m4\test-build\build\Publisher.key"
node desktop/windows/m3/verify.mjs --m4
node desktop/windows/m1/verify.mjs --m4
node desktop/windows/m4/lifecycle.mjs
node desktop/windows/m4/release-check.mjs
```

自动验收覆盖隔离安装、更新、回退、签名、真实 WPF 与 Mihomo、本机代理转发、CLI、令牌权限、备份跨实现解密、冷备转换和 20 次启停。真实设备只读扫描。设备写入、在线订阅、入口时序、Roxy 等依赖使用模拟输入。未在生产 Docker 数据或真实设备上做切换验收。测试配置和截图留在用户本机的 QA 目录，仅供排障。
