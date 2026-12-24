# M7 内测构建 1.9.1 桌面界面逐页对照

对照依据是本次工作区的 `src/App.jsx`、`src/pages`、相关组件、`src/workspace.css`、`src/choices.css` 和用户提供的设备页截图。未登录正在服务的 Docker 网页，未刷新订阅或操作生产设备。网页源码和运行容器中的静态包可能有版本差异。

| 网页入口 | WPF 实现 | 核对重点 |
| --- | --- | --- |
| 顶栏和侧栏 | Workspace.cs、Window.xaml | 标志、服务状态、跟随系统及浅深主题、刷新、退出、代理数、五项主导航、折叠高级工具和版本入口 |
| 首页 | ProxyPage.cs | 首次使用引导、启用和异常摘要、订阅和节点跳转、地区统计、前五个常用代理 |
| 我的代理 | ProxyPage.cs | 旗标和端口尾号、搜索、订阅和地区及状态筛选、五种排序、重命名、节点切换、协议复制、连接检测、八次出口分布、会话与修复 |
| 新建和修改代理 | ProxyPage.cs、m1/Dialogs.cs | 右侧抽屉、带旗标的节点选择、批量选择、排序、协议和策略、失效节点提示。桌面代理端口为 29600–29699 |
| 订阅管理 | CatalogPage.cs、m6/Import.cs | 订阅链接和配置预览、第三方客户端导入、优先级、刷新周期、启停和删除、订阅库状态。支持的在线来源可重新获取或确认后复制完整地址 |
| 入口观察 | m2/Features.cs、m6/Candidates.cs | 从受支持的订阅和代理进入，保留观察计划、候选记录和复验 |
| 节点列表 | CatalogPage.cs | 地区图标、搜索筛选和排序、百条分页、当前页选择、测速、任务取消和历史。读取内核和本机最近样本，不因查看页面自动测速 |
| 设备接入 | AccessPage.cs、PathDiagnostics.cs | 模拟器与浏览器页签、跨平台设备下拉、模式与代理池选择、接入后验证、已配置设备、断开恢复、轻量代理清理后接入、直连对照、P1、整机 VPN 出口验证 |
| 浏览器 | AccessPage.cs、m2/Features.cs | Roxy 连接设置、绑定和启动窗口、代理会话、普通浏览器 HTTP 或 SOCKS5 地址复制 |
| 系统设置 | AccessPage.cs、m2/Tools.cs | 常规、自动化 API 与 OpenAPI、令牌状态、备份和恢复、版本和诊断。保留桌面更新、回退与迁移入口 |
| 运行监控 | CatalogPage.cs、m6/Monitoring.cs | 近 24 小时出口统计、按小时汇总的失败趋势、各端口验证和历史、后台检测设置 |
| 操作记录 | ActivityLog.cs | 结果筛选、关键词、时间、来源、状态、翻页和清理 |

## 平台差异

- 不嵌入浏览器。沿用 Windows 字体栅格化、窗口边框、原生弹窗、菜单和文件选择器。网页的 259 张圆形地区 SVG 和 Phosphor 图标在构建时转换并嵌入桌面程序。未识别的地区或尚未确定活动节点的跨地区代理显示地球。
- 仅迁移了管理账号时才显示登录。退出应用会停止代理和本次连接。版本按钮进入本地签名包更新和回退页。
- 本机 ADB 直接连接设备，无需 Docker 桥接。轻量代理的“验证代理出口”核对设备系统设置及映射后，从电脑端查询代理出口。“检测直连”从 Android 分别通过直连和代理查询，涉及明文 HTTP 和真实出口 IP。网络诊断需用户主动执行；未接入时临时建立 ADB 映射，结束后移除。P1 仅支持已核实归属和系统版本的本机模拟器，可能安装配套应用并申请临时 VPN。排队接入仅在本次桌面应用运行期间有效。
- 节点与监控使用桌面刷新和任务轮询机制。入口观察、订阅导入、令牌和历史记录保留独立 WPF 窗口，交互与网页的行内展开方式有差别。

## 离线检查

使用示例节点和代理池分别以 1385 和 960 的窗口宽度渲染 13 个页面或子页。另覆盖空设备列表、四类平台混排、切换后保留选择、Pie64 模式限制、代理池失效、等待清理、已连接、深色主题及更新窗口。输出到 `.artifacts/windows-m7-ui/review`。另以内存消息回放检查 P1 六轮协议和两次重连逻辑。此测试不连接真实 ADB、外部服务或用户订阅，也不执行正式升级、切换和回退。渲染检查不代表完整业务验收或像素级一致。

从仓库根目录重新生成隔离画面，使用独立的 review-payload 目录，不覆盖发布包。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File desktop/windows/m4/compile.ps1 -M7 -Review -Payload "$pwd\.artifacts\windows-m7-ui\review-payload"
```

BlueStacks 已启动且共享 ADB 已识别实例时，可在构建后只读检查真实设备归属、版本限制和重复传输：

```powershell
node desktop/windows/m5/tests/scan.mjs .artifacts/windows-m7/build/payload/ProxyPortManager.exe --expect-bluestacks
```
