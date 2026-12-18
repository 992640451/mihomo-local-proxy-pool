# Windows 桌面版 M2

双击 `.artifacts\windows-m2\ProxyPortManager.exe`，保留整个目录中的 app 和 runtime。此版本是本机开发构建，未制作签名安装包。M2 从空配置开始，数据保存在 `%LOCALAPPDATA%\Proxy Port Manager\desktop-m2`。M1 和 Docker 都可以继续使用原有数据。

| 用途 | 仅限本机的端口 |
| --- | --- |
| 代理池 | 29600–29699 |
| 自动化 API | 29780，默认关闭 |
| Mihomo 控制接口 | 29781，每次启动使用随机密钥 |
| 独立 ADB | 29782，仅在需要接入且未发现共享 ADB 时尝试启动 |

## 使用

- 在「订阅与节点」添加可信来源的公网订阅或 Clash YAML。在「我的代理」创建代理池。固定节点、主备切换、自动优选、稳定均衡及按连接轮询沿用 [M1 的用法](../m1/README.md)。在线订阅每小时刷新，退出后停止。
- 会话轮换需要至少两个节点。空闲时拒绝转发，每次开始检测并固定到可用节点，下次跳过上一次所用节点。结束时阻断转发并清理旧连接。异常退出后需要在界面结束未完成的会话。此策略不用于 Android 轻量接入。
- 在「浏览器与会话」连接本机 Roxy，读取团队和窗口，绑定到会话轮换池。勾选同步后，启动时会将代理地址写到对应 Roxy 配置，解绑和退出不会替用户改回。不勾选时需确保窗口已使用该代理。关闭 Roxy 窗口后会自动结束会话。退出桌面版会终止桌面代理，不会关闭外部浏览器。
- 在「入口观察」为匹配的自由猫订阅选择目标和频率。已绑定的符合条件的节点自动纳入范围。保存后复制脚本，在本机客户端里检查并手动应用到匹配的配置。客户端未匹配或脚本版本不一致时不会开始采样。关闭观察或退出会停止采样，观察结果不自动改写入口。
- 「设置与自动化」可选择跟随系统、浅色或深色，开启定时检测并设置间隔。定时检测默认关闭。启用后会通过节点发出测试流量。「诊断与迁移」可检查控制接口、监听、节点引用、调度和七个库。
- 关闭窗口会退出，最小化后继续运行。未注册登录启动、计划任务、Windows 服务或独立更新程序。内置工作进程、Mihomo 和桌面版启动的采样进程随应用退出。安装和升级见 [M3](../m3/README.md)。

## 自动化

在「设置与自动化」创建最小权限的令牌并开启 API。令牌只在创建成功时显示一次。使用 `Authorization: Bearer <令牌>`，契约地址为 `http://127.0.0.1:29780/api/v1/openapi.json`。只暴露已有 v1 合同，拒绝网页 Cookie、带 Origin 的请求和未授权访问。两项写权限同时授予时允许导出、预检和恢复含凭据的配置，谨慎授权。

随附的 ppm.cmd 默认指向 29780。示例需先将令牌单独保存在当前用户可读的文件中。旧版 CLI 可通过 `--url http://127.0.0.1:29780` 访问，M2 不占用 4173。

```powershell
$env:PPM_API_TOKEN_FILE = "$env:LOCALAPPDATA\ppm-token.txt"
& .\.artifacts\windows-m2\ppm.cmd doctor
& .\.artifacts\windows-m2\ppm.cmd ports list
```

## 演练和冷备转换

**日常试用无需迁移。** 在「诊断与迁移」中点击「开始演练」，会调用本机 Docker Desktop。工具对 proxy-port-manager 的 /data 以只读方式打开七个 SQLite 库，用 SQLite 在线备份生成短期副本，并检查数据版本及 JSON 变化。当源数据不稳定时中止。应用只在私有进程管道传递所需密钥，临时工作目录位于桌面用户数据目录中，正常完成或报错后清理。

演练逐库检查结构、完整性和外键，验证订阅和浏览器密钥解密，重新加密后检查节点、策略、端口、令牌权限、绑定及会话游标。旧代理池按端口顺序映射到 29600 起的端口。演练在临时目录还原原始文件并对比 SHA-256 清单。它不会启动副本中的代理池、接管设备或切换正式部署。

如已有完整冷备，可用构建产物中的 stage.ps1 创建**新的候选目录**。Backup 指向独立管理器冷备目录，保留同一时点的 SQLite 和 WAL。ConfigFile 使用对应的生效部署配置，包含原密钥及账号认证配置。禁止指向正在使用的数据库。命令不停止容器，不自动切换当前用户目录，目标已存在时拒绝执行。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .artifacts/windows-m2/stage.ps1 -Backup D:\PPM-Backup\data -ConfigFile D:\PPM-Backup\config.env -Destination D:\PPM-Backup\desktop-candidate
```

候选目录的新主密钥由当前 Windows 用户的 DPAPI 保护。若原部署启用了登录，保留对应的管理账号验证，支持记住登录 30 天。API 默认关闭，定时检测和入口观察需重新启用。设备旧记录只存档，不自动接管。浏览器绑定和会话游标跟随端口映射。日志、冷备、运行中的 core/config.yaml、验收目录及候选目录均不应公开。强制结束程序可能遗留临时文件。

正式切换仍需按[桌面方案](../../../docs/WINDOWS_DESKTOP_DESIGN.md)冻结写入、完整冷备两个卷并核对端口和外部会话。本阶段未做生产切换。回退演练只验证管理器数据文件恢复，不代替两个卷的冷备。

## 构建和验收

在仓库根目录使用 Windows x64、.NET Framework 4.8、Node.js 22.23.5 和已安装的项目依赖。构建脚本复用 M1 的窗口、设备和进程管理，加入 M2 模块和本机 API 依赖。关闭待构建的桌面实例，保留 Docker 正常运行。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m2/build.ps1
node desktop/windows/m1/verify.mjs --m2
node --test tests/entryMonitor.test.mjs
```

自动验收使用独立 QA 目录、本机测试代理、真实 Mihomo、真实 WPF 表单和受限 API。远程订阅、Roxy、入口客户端、授权失败、热拔插与设备设置写入使用模拟数据。Docker 副本演练单独触发，不属于默认测试。
