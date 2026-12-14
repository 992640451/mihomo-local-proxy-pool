import {
  ArrowRight,
  Check,
  Copy,
  GlobeHemisphereEast,
  LinkSimple,
  PlugsConnected,
  Plus,
  Stack,
} from "@phosphor-icons/react";
import { formatDuration } from "../components/ui.jsx";

export function OverviewPage({ ports, nodes, providers, countries, create, navigate, runtime }) {
  const ready = nodes.length > 0;
  const configured = ports.some((port) => !port.isGlobal);
  const enabled = ports.filter((port) => port.enabled);
  const issues = enabled.filter(
    (port) => port.nodeWarning || ["offline", "partial", "error"].includes(port.listenerCheck?.state),
  );
  const tested = enabled.filter((port) => port.listenerCheck?.state === "online").length;
  const summary = !enabled.length
    ? "在「我的代理」中启用代理"
    : issues.length
      ? `${issues.length} 个代理需要检查`
      : tested
        ? `${tested} 个代理最近一次连接测试正常`
        : "点击「测试连接」检查代理是否可用";
  const steps = [
    [LinkSimple, "添加订阅", "粘贴服务商提供的订阅链接，或导入 YAML 配置。"],
    [Stack, "选择节点", "选择一个或多个节点，自动分配本地端口。"],
    [Copy, "开始使用", "复制代理地址到应用，或连接模拟器。"],
  ];
  return (
    <>
      <div className="home-heading">
        <h1>首页</h1>
        {configured && ready && (
          <button className="button primary" onClick={create}>
            <Plus weight="bold" />
            新建代理
          </button>
        )}
      </div>
      {!configured || !ready ? (
        <section className="welcome">
          <div className="welcome-intro">
            <span className="welcome-mark">
              <PlugsConnected size={34} weight="duotone" />
            </span>
            <h2>{ready ? "创建你的第一个代理" : configured ? "请检查订阅" : "从添加订阅开始"}</h2>
            <p>
              {ready
                ? `已找到 ${nodes.length} 个节点，选好节点即可创建代理。`
                : "导入自己的订阅，创建应用可用的本地代理。"}
            </p>
            <button className="button primary" onClick={ready ? create : () => navigate("subscriptions")}>
              {ready ? "新建代理" : providers.length || configured ? "管理订阅" : "添加订阅"}
              <ArrowRight weight="bold" />
            </button>
          </div>
          <ol>
            {steps.map(([Symbol, title, hint], index) => (
              <li key={title} className={index === Number(ready) ? "current" : ""}>
                <span>{ready && !index ? <Check weight="bold" /> : <Symbol size={22} />}</span>
                <div>
                  <strong>
                    {index + 1}. {title}
                  </strong>
                  <p>{hint}</p>
                </div>
              </li>
            ))}
          </ol>
        </section>
      ) : (
        <section className="home-summary">
          <div>
            <span className="welcome-mark">
              <GlobeHemisphereEast size={33} weight="duotone" />
            </span>
            <div>
              <h2>{enabled.length} 个代理已启用</h2>
              <p>{summary}</p>
            </div>
          </div>
          <div className="summary-links">
            <button onClick={() => navigate("subscriptions")}>
              <strong>{providers.length}</strong>订阅
            </button>
            <button onClick={() => navigate("nodes")}>
              <strong>{nodes.length}</strong>节点
            </button>
            <details>
              <summary>
                <strong>{countries.length}</strong>地区
              </summary>
              <div className="region-panel">
                {countries.map((c) => (
                  <div key={c.code}>
                    {c.name}
                    <b>{c.count}</b>
                  </div>
                ))}
                <small>
                  服务已运行 {formatDuration(runtime.processUptimeSeconds)} · {runtime.platform}
                </small>
              </div>
            </details>
          </div>
        </section>
      )}
    </>
  );
}
