# Windows 桌面版

原生版入口见 [M4 安装、运行与验收](m4/README.md)。M4 独立安装，日常运行只需桌面主程序和 Mihomo。M2、M3、M4 使用各自的数据，共用桌面端口，请一次只运行其中一个版本。

原有安装版见 [M3 安装、更新与回退](m3/README.md)。

日常开发版入口见 [M2 使用和验收说明](m2/README.md)，包含会话轮换、Roxy、入口观察、API 和迁移演练。

需要日常代理池、订阅和 MuMu 接入时，请使用 [M1 桌面版](m1/README.md)。下文只介绍独立的 M0 生命周期测试程序。

M0 用一个本机测试池验证 [桌面设计](../../docs/WINDOWS_DESKTOP_DESIGN.md) 的进程生命周期。双击 `.artifacts\windows-m0\ProxyPortManager.exe`，保留同目录下的 `runtime` 和 `app`。普通用户权限即可运行。首次启动会在程序旁创建可写的 `profile` 目录。

- 「重新检测」让工作进程通过 Mihomo 的 Mixed 监听向本机 HTTP 探针发送随机挑战，并检查本次启动对应的响应。界面显示本机往返耗时。测试池拒绝其他目标，请勿把它配置为日常代理。
- 「停止测试池」同时回收内置 Node 和 Mihomo，保留窗口。端口占用或子进程异常时，窗口显示故障并提供重试入口。
- 最小化后可双击托盘图标或再次启动同一应用恢复窗口。右键托盘可打开窗口、复制地址、重新检测或退出。关闭窗口或选择「退出」结束整个桌面实例。
- 本阶段不读取生产订阅、Docker 数据卷和项目 `.env`，不连接设备，不修改系统代理或自启动设置。没有桌面管理 HTTP 服务、独立 ADB 桥接或常驻守护。真实代理池和设备管理属于 M1。

## 构建与验收

在仓库根目录运行。目标为 Windows 10/11 x64，使用 .NET Framework 4.8 自带编译器和 WPF。构建机需有 x64 Node.js 22 或更高版本。首次构建默认通过仓库下载工具获取已锁定的 Windows Mihomo 1.19.28，也可用 `-CorePath` 指定相同校验值的本机内核。重建或验收前请退出 M0 测试版。无需停止 Docker 版。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/build.ps1
node desktop/windows/verify.mjs
```

构建只复制桌面工作进程、现有 `server/runtime/coreSupervisor.mjs`、两个运行时可执行文件，不复制生产数据。输出为本机开发目录，尚未签名或制作安装包。运行生成的 `profile/core/config.yaml` 含临时控制密钥，勿打包分享。

| 回环 TCP 端口 | 用途 |
| --- | --- |
| 29473 | 本次启动的随机挑战响应 |
| 29474 | 带随机密钥的 Mihomo Controller |
| 29475 | 仅面向上述本机探针的 Mixed 测试池 |

任一端口被占用时显示冲突，保留原有程序和端口。桌面程序和工作进程通过限当前用户的随机命名管道通信。桌面主程序用 [Windows 进程创建属性](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute) 将工作进程在创建时加入 Job Object。仅主程序持有作业句柄，正常退出先请求停止，异常退出由 Windows 回收作业进程。单实例互斥量和唤醒事件限定在当前 Windows 会话。

验收脚本以 `--verify` 启动真实窗口和内核，通过标准输入调用按钮与托盘菜单处理器，不显示测试托盘图标。覆盖三个端口冲突、不同目标的拒绝转发、单实例、托盘恢复、重新检测、停止再启动、启动中退出、工作进程和内核单独崩溃、连续 20 次启停、强制结束主程序与再次启动。检查子进程 PID 和三个端口能否重新绑定。界面检查图位于 `profile/verify.png`。普通启动未开放测试输入。
