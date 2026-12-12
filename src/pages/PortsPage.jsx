import { useEffect, useMemo, useState } from "react";
import { Icon, PageHead, Select } from "../components/ui.jsx";
import { ProxySessionControl } from "../components/ProxySessionControl.jsx";
import { ListenerCheck } from "../components/ports/ListenerCheck.jsx";
import { PoolVerificationDialog } from "../components/ports/PoolVerificationDialog.jsx";
import { PortDrawer } from "../components/ports/PortDrawer.jsx";
import { ProxyAddressCopy } from "../components/ports/ProxyAddressCopy.jsx";
import { usePortActions } from "../hooks/usePortActions.js";
import { enrichPorts, filterEnrichedPorts } from "../domain.js";

const EMPTY_FILTERS = {
  provider: "全部订阅",
  country: "全部国家",
  status: "全部状态",
  query: "",
};

export function PortsPage({ ports, setPorts, nodes, providers, countries, reloadPorts }) {
  const [filters, setFilters] = useState(EMPTY_FILTERS),
    [drawer, setDrawer] = useState({ open: false, mode: "new", id: null }),
    [copyNotice, setCopyNotice] = useState(null);
  const {
    testing, verifying, deleting, applying, reloading, applyError,
    verification, setVerification, reload, save, test, verify, remove,
  } = usePortActions({ drawer, setDrawer, setPorts, reloadPorts });
  const enriched = useMemo(() => enrichPorts(ports, nodes), [ports, nodes]);
  const visible = useMemo(() => filterEnrichedPorts(enriched, filters), [enriched, filters]);
  const selected = enriched.find((p) => p.id === drawer.id);
  useEffect(() => {
    if (!copyNotice) return undefined;
    const timer = window.setTimeout(() => setCopyNotice(null), 2600);
    return () => window.clearTimeout(timer);
  }, [copyNotice]);
  return (
    <div className="page-stack">
      <PageHead
        eyebrow="PORT POOLS"
        title="代理端口"
        description="每个端口由独立的 Mihomo 监听和策略组提供服务，可使用已导入订阅中的节点，并按所选策略自动路由。"
        action={<button className="button ghost" disabled={reloading} onClick={reload}>{reloading ? "正在读取…" : "重新读取服务端配置"}</button>}
      />
      {applyError && (
        <div className="toast danger">
          <span>!</span>
          {applyError}
        </div>
      )}
      {copyNotice && (
        <div
          className={`toast copy-toast ${copyNotice.tone}${applyError ? " stacked" : ""}`}
          role="status"
          aria-live="polite"
        >
          <span>{copyNotice.tone === "danger" ? "!" : "✓"}</span>
          {copyNotice.text}
        </div>
      )}
      <section className="control-panel">
        <div className="toolbar">
          <button
            className="button create"
            onClick={() => setDrawer({ open: true, mode: "new", id: null })}
          >
            新建端口池
            <Icon name="plus" />
          </button>
          <Select
            value={filters.provider}
            onChange={(provider) => setFilters({ ...filters, provider })}
          >
            <option>全部订阅</option>
            {providers.map((p) => (
              <option key={p.id}>{p.name}</option>
            ))}
          </Select>
          <Select
            value={filters.country}
            onChange={(country) => setFilters({ ...filters, country })}
          >
            <option>全部国家</option>
            {countries.map((c) => (
              <option key={c.code}>{c.name}</option>
            ))}
          </Select>
          <Select
            value={filters.status}
            onChange={(status) => setFilters({ ...filters, status })}
          >
            <option>全部状态</option>
            <option>在线</option>
            <option>已停用</option>
            <option>节点异常</option>
          </Select>
          <label className="search">
            <Icon name="search" />
            <input
              value={filters.query}
              onChange={(e) =>
                setFilters({ ...filters, query: e.target.value })
              }
              placeholder="搜索端口 / 策略 / 节点 / 国家"
            />
          </label>
        </div>
        <div className="table-wrap">
          <table className="ports-table">
            <colgroup>
              <col className="col-port" />
              <col className="col-protocol" />
              <col className="col-provider" />
              <col className="col-country" />
              <col className="col-route" />
              <col className="col-check" />
              <col className="col-status" />
              <col className="col-actions" />
            </colgroup>
            <thead>
              <tr>
                <th>端口</th>
                <th>协议</th>
                <th>订阅</th>
                <th>国家</th>
                <th>节点池策略</th>
                <th>监听检测</th>
                <th>配置状态</th>
                <th>操作</th>
              </tr>
            </thead>
            <tbody>
              {visible.map((p) => {
                const providerNames = [
                    ...new Set(p.nodes.map((n) => n.provider)),
                  ],
                  countryNames = [...new Set(p.nodes.map((n) => n.country))];
                return (
                  <tr key={p.id}>
                    <td className="port-cell">
                      <ProxyAddressCopy port={p} onNotice={setCopyNotice} />
                    </td>
                    <td>{p.protocol}</td>
                    <td
                      title={
                        p.isGlobal ? "系统配置" : providerNames.join("、")
                      }
                    >
                      {p.isGlobal ? "系统配置" : providerNames[0] || "无有效关联"}
                      {!p.isGlobal && providerNames.length > 1
                        ? ` +${providerNames.length - 1}`
                        : ""}
                    </td>
                    <td>
                      <span className="country">
                        {p.isGlobal
                          ? p.egress
                            ? `${p.egress.flag || "🌐"} ${p.egress.country}`
                            : "🌐 待检测"
                          : `${p.node?.flag || ""} ${countryNames[0] || "—"}${countryNames.length > 1 ? ` +${countryNames.length - 1}` : ""}`}
                      </span>
                    </td>
                    <td>
                      <div className="pool-summary">
                        <strong>
                          {p.routeName ||
                            `${p.strategyMeta.label} · ${p.nodes.length} 节点`}
                        </strong>
                        <small>
                          {p.isGlobal
                            ? p.egress
                              ? `当前出口：${p.egress.region || p.egress.country}${p.egress.city ? ` · ${p.egress.city}` : ""} · ${p.egress.ip}`
                              : "点击检测获取当前出口国家"
                            : p.strategy === "session-round-robin"
                              ? "本次使用固定节点；结束后再次开始轮换"
                            : p.activeNodeName
                              ? `当前活动：${p.activeNodeName}`
                              : p.node
                                ? `当前首选：${p.node.name}`
                                : "无可用节点"}
                        </small>
                        {p.strategy === "session-round-robin" && p.enabled && <ProxySessionControl port={p.port} onChange={proxySession => setPorts(current => current.map(item => item.port === p.port ? { ...item, proxySession } : item))} />}
                        {p.nodeWarning && (
                          <small className="node-warning" title="关联节点已不在当前有效订阅中；端口配置仍保留，可修改节点或删除端口。">
                            {p.nodeWarning}
                          </small>
                        )}
                      </div>
                    </td>
                    <td className="check-cell">
                      <ListenerCheck port={p} testing={testing === p.id} />
                    </td>
                    <td className="status-cell">
                      <span
                        className={`status-pill ${p.nodeWarning ? "warning" : p.enabled ? "online" : "offline"}`}
                      >
                        {p.enabled === false
                          ? "已停用"
                          : p.nodeWarning
                            ? "节点异常"
                            : p.isGlobal
                              ? "全局监听"
                              : p.managedBy === "embedded-mihomo"
                                ? "受管监听"
                                : p.managedBy === "mihomo"
                                  ? "Mihomo 监听"
                                  : "已启用"}
                      </span>
                    </td>
                    <td className="actions-cell">
                      <div className="actions">
                        {!p.isGlobal && (
                          <button
                            disabled={applying || deleting === p.id || Boolean(p.proxySession)}
                            onClick={() =>
                              setDrawer({ open: true, mode: "edit", id: p.id })
                            }
                          >
                            {applying ? "应用中" : "修改"}
                          </button>
                        )}
                        <button
                          disabled={
                            testing === p.id ||
                            deleting === p.id ||
                            verifying === p.id
                          }
                          onClick={() => test(p)}
                        >
                          {testing === p.id ? "检测中" : "检测"}
                        </button>
                        {!p.isGlobal && (
                          <button
                            disabled={
                              verifying === p.id ||
                              deleting === p.id ||
                              testing === p.id
                            }
                            onClick={() => verify(p)}
                          >
                            {verifying === p.id ? "验证中" : "验证"}
                          </button>
                        )}
                        {!p.isGlobal && (
                          <button
                            className="delete"
                            disabled={deleting === p.id || verifying === p.id || Boolean(p.proxySession)}
                            onClick={() => remove(p)}
                          >
                            {deleting === p.id ? "删除中" : "删除"}
                          </button>
                        )}
                      </div>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
          {!visible.length && (
            <div className="empty-state">没有符合条件的端口</div>
          )}
        </div>
      </section>
      {drawer.open && (
        <PortDrawer
          mode={drawer.mode}
          port={selected}
          ports={ports}
          nodes={nodes}
          providers={providers}
          countries={countries}
          onClose={() => setDrawer({ ...drawer, open: false })}
          onSave={save}
        />
      )}
      <PoolVerificationDialog
        verification={verification}
        onClose={() => setVerification(null)}
      />
    </div>
  );
}
