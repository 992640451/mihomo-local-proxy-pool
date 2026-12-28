# 1.7.6 订阅兼容补丁

本分支的主工程是 1.6.3，缺少第三方订阅模块。此覆盖配置从固定摘要的 1.7.6 镜像构建，不依赖本机的旧补丁目录。它保留用户设置的订阅名称，仅对本机只读数据库中的合规 IPv4 地址使用固定订阅域名，不改变手动上传校验。镜像还使用本分支的 Roxy 客户端。

在仓库根目录用 PowerShell 执行（需要 Docker Desktop 和已配置的项目）：

```powershell
$env:PPM_ZIYOUMAO_DB = Join-Path $env:APPDATA 'ziyoumao\ziyoumao\database.sqlite'
if (!(Test-Path -LiteralPath $env:PPM_ZIYOUMAO_DB -PathType Leaf)) { throw '请先确认客户端数据库路径' }
$env:COMPOSE_FILE = "$(Resolve-Path compose.yaml);$(Resolve-Path patches/1.7.6/compose.yaml)"
npm run docker:update
```

构建时用临时数据库离线验证读取、名称和地址脱敏。首次部署时覆盖配置挂载单个数据库文件。已登记的受管部署沿用原数据卷与挂载；运行前请确认其部署配置已有只读挂载 `/imports/ziyoumao/database.sqlite`。仅设置环境变量不会修改已登记的挂载。

此配置只针对 1.7.6。新终端中重新构建前需再次设置以上变量；默认构建走主工程，网页升级也可能替换补丁镜像。
