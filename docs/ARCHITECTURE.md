# 架构与演进约定

简体中文 · [English](ARCHITECTURE_EN.md)

本文记录 Proxy Port Manager 的模块边界和兼容性约定，供功能开发、数据库变更和 Pull Request 审查使用。

## 架构速览

这是**模块化单体**：React 管理界面通过 HTTP 调用同一个 Node.js / Express 管理服务，各业务模块共用一个进程；SQLite 保存本地状态，Mihomo 独立负责代理流量。浏览器和管理服务都不转发用户的代理流量。便携版与容器版共用服务入口，不需要为每个模块单独部署。

以修改端口为例：界面在 `PortDrawer` 选择节点，`usePortActions` 发送请求，`server/routes/ports.mjs` 负责校验和调度，内置模式交给 `embeddedCore.mjs`，外部配置模式交给 `mihomoConfig.mjs`。修改策略规则时先看 `shared/portConfig.js`，避免前后端各实现一套。

## 运行边界

- `server/index.mjs` 暴露启动和停止接口、处理进程信号；仅导入不打开数据库或监听端口。并发启动共用实例，停机完成后可再次启动。
- `server/runtime/application.mjs` 按顺序打开存储、组装服务和 HTTP 应用、准备核心、监听并启动后台任务。停机先等待 HTTP 请求结束，再停后台任务、关闭数据库；启动失败也会释放已接管的资源。
- `server/runtime/config.mjs` 解析启动配置和路径，`stores.mjs` 管理 SQLite 连接，`services.mjs` 连接业务服务和核心适配器，`background.mjs` 串行处理维护状态切换。
- `server/http/app.mjs` 装配中间件和路由。先注册健康检查和登录入口，再要求认证；保留 v1 白名单和 API 404 在前端回退之前的顺序。
- `server/routes/` 按认证、订阅、端口和系统状态拆分 HTTP 路由。
- `server/http/` 提供请求上下文和统一响应，不承载业务规则。
- `server/security/` 提供可复用的安全边界；返回错误、写日志或生成诊断数据前必须先脱敏。
- `server/database/` 提供数据库版本迁移；存储模块只声明自己的有序迁移。
- `server/automation/` 维护显式 v1 路由白名单、OpenAPI、请求校验与令牌存储，界面新增路由不会自动向令牌开放。
- `server/observability/` 分离 Controller 访问、持久化与任务调度；检测任务持有恢复互斥租约，后台检测默认关闭。
- `server/proxySessions.mjs` 与 `server/proxySessionStore.mjs` 维护代理使用会话状态机和持久化游标；`server/browser/` 只负责浏览器适配与加密绑定，不参与节点轮换算法。
- `server/recovery/` 负责加密备份、恢复差异、签名计划、互斥与失败回滚；`server/audit/`、`server/diagnostics/` 负责脱敏运维信息。
- `src/api.js` 是浏览器端 API 边界，负责请求发送和错误响应兼容。
- `src/App.jsx` 负责登录状态、导航和工作区。`src/pages/` 保存页面，`src/components/ports/` 保存端口专用组件，`src/hooks/` 管理请求和状态。退出登录会卸载工作区，刷新目录时取消旧请求。
- `src/domain.js` 批量关联端口与节点，筛选复用已关联的行。`Clock.jsx` 只通知需要计时的组件，运行时长从最近一次服务端采样起算。

## 数据库迁移

订阅、登录会话、代理使用会话、浏览器接入、API 令牌、审计和可观测性数据库使用 SQLite `PRAGMA user_version` 记录结构版本。迁移必须遵守：

1. 版本从 1 开始连续递增，不得修改已发布迁移。
2. 每次迁移在单个 `BEGIN IMMEDIATE` 事务中运行。
3. 升级已有数据库前，程序会执行 WAL checkpoint，并在数据库同目录生成带旧版本号和时间戳的备份。
4. 迁移失败必须回滚，且不得推进 `user_version`。
5. 新迁移需包含新建数据库、从上一版本升级、失败回滚和数据保留测试。
6. 程序遇到高于自身支持版本的数据库时应拒绝启动，避免旧程序破坏新数据。

迁移备份只用于升级失败时的紧急回退，不能替代停服后的数据目录备份或应用的加密配置备份。配置恢复包不包含认证、登录会话、活动代理使用会话、浏览器 API 密钥/绑定、令牌、审计或可观测性历史/设置。

## 代理使用会话边界

`session-round-robin` 在未开始时生成只含 `REJECT` 的策略组。开始操作先阻断并清理旧连接，再按持久化游标寻找与上次不同的健康节点；只有 Controller 确认策略组被限制到唯一节点后才提交 `active`。结束操作重新阻断、清理连接并提交 `ended`。开始标识用于幂等重试，旧会话 ID 不能结束较新的会话。

活动绑定与游标必须跨应用和核心重启保存；中断的过渡状态转为 `recovery-required`，不能推测浏览器已经退出。恢复配置只携带端口策略，不携带活动会话或浏览器绑定，并在存在未结束会话时拒绝执行。浏览器适配器只能在确认目标窗口关闭后结束准确的会话；状态不确定时保留绑定。

## 版本化 API 与恢复边界

`/api/v1` 的 21 个操作由 `server/automation/contract.mjs` 定义，应用版本与 API v1 独立演进。新增响应字段允许向后兼容，破坏性变更需新 API 主版本；未版本化接口不接受 API 令牌。权限与 CLI 约定见 [自动化指南](../AUTOMATION.md)，会话状态机的用户约定见 [会话轮换指南](BROWSER_SESSIONS.md)。

配置应用必须使用同包、同配置摘要且未过期的签名计划。变更期间冻结冲突操作；订阅激活须等待核心重载确认，失败恢复快照与核心配置。数据库和外部核心不是分布式事务，回滚失败必须显式报告，不得宣称无条件原子提交。

## API 错误契约

成功响应保持各资源原有结构。失败响应统一为：

```json
{
  "error": {
    "code": "SUBSCRIPTION_REFRESH_FAILED",
    "message": "订阅刷新失败",
    "detail": "已脱敏的可操作诊断信息",
    "requestId": "c534f90b-7a9b-4c15-8905-e88a477db736",
    "meta": {}
  }
}
```

- `code` 是供程序判断的稳定标识。
- `message` 是面向用户的稳定描述。
- `detail` 和 `meta` 可省略，且必须经过脱敏。
- 每个请求返回 `X-Request-Id`；安全格式的客户端请求 ID 会被透传，否则由服务端生成。
- 不得在错误中返回订阅原文、完整订阅 URL、节点凭据、认证 Cookie、控制器密钥或用户主目录。

## 修改检查

涉及应用或服务端代码时，至少执行：

```bash
npm test
npm run build
docker compose --env-file .env.example config --quiet
npm run docker:update
```

数据库、错误响应或安全边界变化还应增加相应的升级和泄密回归测试。
