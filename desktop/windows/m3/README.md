# Windows 桌面版 M3

## 首次安装

1. 在 Windows 10/11 x64 上退出 M2 桌面开发版，保留正在使用的 Docker 版。M2 和 M3 都使用本机 29600–29699、29780–29782 端口。M3 使用 .NET Framework 4.8，自带 Node.js 和 Mihomo。
2. 双击 `.artifacts\windows-m3\ProxyPortManager-1.6.6-Setup.exe`，选择「安装」。仅安装到当前用户，安装完成后可从开始菜单打开 Proxy Port Manager。
3. 初次安装使用空配置。不会导入 M1、M2 或 Docker 的数据，也不会接管原代理端口或修改旧桥接。日常操作见 [M2 功能说明](../m2/README.md)。最小化后应用继续运行，关闭窗口或从托盘退出时结束。不注册登录启动项、服务、计划任务或常驻更新器。

安装器未使用 Windows Authenticode 证书，系统可能显示未知发布者。请使用可信来源的安装器。可用 `Get-FileHash` 将 SHA-256 与可信构建生成的同名 `.sha256` 文件对照。

## 更新和回退

- 在「设置与自动化」点「选择更新包」，选择更高版本的本地 `.ppm` 文件。应用核对签名和摘要，通过后才会请求确认退出。请先结束活动会话，确保设备已恢复。当前版本的同名更新包无需再装。
- 一次性维护程序重新验签，复制并核对数据，在新目录解压并逐个校验程序文件。启动检查会加载窗口、检查内核、数据库与端口，不会接入设备、开启自动化 API 或调度检测。检查通过后一次切换程序和数据的路径。请预留至少 640 MiB 加一份当前数据的空间。
- 切换前检查失败会继续使用原版本。中途断电或结束维护程序后，重新从开始菜单启动即可按已生效的版本清理未完成的准备工作。首次安装中断时重新运行安装器。
- 切换后发现问题，可在同一页点「回退版本」。恢复上次升级前的程序和整份数据，升级后新增的内容保留在独立目录，不会自动合并。只提供最近一次升级的直接回退入口。旧副本会占用磁盘空间，应用不会自动清除历史数据。
- 如果打不开主窗口，先退出桌面版，再用 PowerShell 启动回退程序。

```powershell
& "$env:LOCALAPPDATA\Programs\Proxy Port Manager\ProxyPortManager.exe" --rollback
```

## 安装目录和卸载

程序位于 `%LOCALAPPDATA%\Programs\Proxy Port Manager`，入口为 `ProxyPortManager.exe`。程序文件按版本实例存放在 `versions`。用户数据位于 `%LOCALAPPDATA%\Proxy Port Manager\desktop-m3`，由 `activation.json` 记录当前和上一个版本对应的 `profiles` 子目录。请勿手动改写指针或备份内容。

在 Windows「已安装的应用」中卸载 Proxy Port Manager。卸载会移除各版本程序、开始菜单快捷方式和当前用户卸载登记，保留数据和历史副本。重新安装相同或更高版本时沿用现有数据。卸载器退出后，临时目录中会留下一份不运行的 `ppm-uninstalled-*.exe`，可以清理。

## 构建和隔离验收

在仓库根目录使用 Windows PowerShell，构建环境与 [M2](../m2/README.md) 相同。发布版本默认取项目版本号，也可以传入 `-Version x.y.z`。更新包只替换版本目录，安装入口和更新协议保持不变。如需更换安装入口或签名密钥，请先备份数据，卸载后用可信的新安装器重装。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m3/build.ps1
```

首次构建生成 RSA 3072 位签名密钥，使用当前 Windows 用户的 DPAPI 保护，保存在 `%LOCALAPPDATA%\Proxy Port Manager Build Keys\desktop-m3.dpapi`。请保留原构建账户和密钥。发布包只嵌入公钥，已安装应用只接受同一密钥签发的 RSA/SHA-256 更新包。该机制独立于 Docker 更新和 Windows 代码签名。

以下测试使用独立密钥、版本目录、模拟订阅、快捷方式和注册表项。请先退出 M2 和 M3，避免占用桌面端口。第二次构建复用同一套应用代码并更换版本文件。正式发布时应完整重建。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m3/build.ps1 -TestBuild -Version 0.1.0
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m3/build.ps1 -TestBuild -Version 0.2.0 -ReusePayload
node desktop/windows/m3/verify.mjs
```

测试覆盖安装、启动、占用保护、签名及摘要校验、强制中断恢复、启动失败、升级、回退点损坏、程序与数据还原、保留用户数据卸载。登录和重启需在允许中断的 Windows 会话单独验收。
