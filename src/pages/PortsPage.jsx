import { useEffect, useMemo, useState } from "react";
import {
  ArrowRight,
  ArrowsDownUp,
  CaretDown,
  DotsThree,
  PencilSimple,
  Plus,
  Pulse,
  SlidersHorizontal,
} from "@phosphor-icons/react";
import { Icon, Select } from "../components/ui.jsx";
import { ProxySessionControl } from "../components/ProxySessionControl.jsx";
import { PortDrawer } from "../components/ports/PortDrawer.jsx";
import { RenameProxyDialog } from "../components/ports/RenameProxyDialog.jsx";
import { RepairNodesDialog } from "../components/ports/RepairNodesDialog.jsx";
import { ProxyAddressCopy } from "../components/ports/ProxyAddressCopy.jsx";
import { ProxyMark } from "../components/ports/ProxyMark.jsx";
import { EntryDialog, useEntrySources } from "../components/EntrySyncPanel.jsx";
import { Menu } from "../components/ports/Menu.jsx";
import { ListenerCheck } from "../components/ports/ListenerCheck.jsx";
import { PoolVerificationDialog } from "../components/ports/PoolVerificationDialog.jsx";
import { usePortActions } from "../hooks/usePortActions.js";
import { OverviewPage } from "./OverviewPage.jsx";
import { filterEnrichedPorts, PORT_SORT_OPTIONS, proxyName, sortPorts } from "../domain.js";

const sortKey = "ppm:portSort";

function savedSort() {
  try {
    const value = localStorage.getItem(sortKey);
    if (Object.hasOwn(PORT_SORT_OPTIONS, value)) return value;
  } catch {}
  return "port-asc";
}

const EMPTY_FILTERS = {
  provider: "全部订阅",
  country: "全部国家",
  status: "全部状态",
  query: "",
};

export function PortsPage({ home, ports, setPorts, catalog, runtime, navigate, openCreate, saveAlias, refresh }) {
  const { nodes, providers, countries } = catalog;
  const [filters, setFilters] = useState(EMPTY_FILTERS);
  const [order, setOrder] = useState(savedSort);
  const sortControl = (
    <Select ariaLabel="代理排序" icon={ArrowsDownUp} value={order} onChange={(value) => {
      setOrder(value);
      try { localStorage.setItem(sortKey, value); } catch {}
    }}>
      {Object.entries(PORT_SORT_OPTIONS).map(([key, label]) => (
        <option key={key} value={key}>{label}</option>
      ))}
    </Select>
  );
  const [drawer, setDrawer] = useState({ open: Boolean(openCreate), mode: "new" });
  const {
    testing,
    verification,
    setVerification,
    applying,
    applyError,
    setApplyError,
    save,
    test,
    remove,
    locked,
  } = usePortActions({
    drawer,
    setPorts,
    saveAlias,
    onSaved(port) {
      setFilters(EMPTY_FILTERS);
      window.scrollTo(0, 0);
      setRecent(port);
      setDrawer({ open: false });
    },
  });
  const [copyNotice, setCopyNotice] = useState(null);
  const [recent, setRecent] = useState(null);
  const justSaved = ports.find((p) => p.port === recent);
  const [showFilters, setShowFilters] = useState(false);
  const [renameId, setRenameId] = useState(null);
  // Freeze the confirmation preview even if the catalog refreshes in the background.
  const entrySources = useEntrySources(nodes);
  const [entry, setEntry] = useState(null);
  const [repairPort, setRepairPort] = useState(null);
  const [repairResult, setRepairResult] = useState(null);
  const renaming = ports.find((p) => p.id === renameId);
  const selected = ports.find((p) => p.id === drawer.id);
  const visible = useMemo(() => {
    if (home) return sortPorts(ports, order).slice(0, 5);
    return sortPorts(filterEnrichedPorts(ports, filters), order);
  }, [home, ports, filters, order]);
  const create = () => {
    if (!nodes.length) return navigate("subscriptions");
    setApplyError("");
    setDrawer({ open: true, mode: "new" });
  };
  const edit = (p) => {
    setApplyError("");
    setDrawer({ open: true, mode: "edit", id: p.id });
  };
  useEffect(() => {
    if (!copyNotice) return undefined;
    const timer = window.setTimeout(() => setCopyNotice(null), 2600);
    return () => window.clearTimeout(timer);
  }, [copyNotice]);
  return (
    <div className="page-stack proxy-page">
      {home ? (
        <OverviewPage {...{ ports, nodes, providers, countries, create, navigate, runtime }} />
      ) : (
        <div className="home-heading">
          <h1>我的代理</h1>
          <button className="button primary" onClick={create}>
            <Plus weight="bold" />
            {nodes.length ? "新建代理" : "添加订阅"}
          </button>
        </div>
      )}
      {applyError && !drawer.open && (
        <div role="alert" className="subscription-error">
          {applyError}
        </div>
      )}
      {copyNotice && (
        <div className={`toast copy-toast ${copyNotice.tone}`} role="status">
          {copyNotice.text}
        </div>
      )}
      {repairResult && (
        <div className="next-step" role="status">
          <span>
            端口 {repairResult.port} 已修复 {repairResult.repaired} 个同名节点。
            {repairResult.remaining > 0 && `另有 ${repairResult.remaining} 个失效节点需手动处理。`}
            {repairResult.reloadRequired && "等待代理内核重载。"}
          </span>
          <button className="dismiss" aria-label="关闭修复提示" onClick={() => setRepairResult(null)}>×</button>
        </div>
      )}
      {justSaved && !justSaved.listenerCheck?.detail && (
        <div
          className={"next-step " + (justSaved.listenerCheck?.state === "online" ? "" : "pending")}
          role="status"
        >
          <span>
            端口 {recent} 已保存。
            {!justSaved.enabled
              ? "当前已停用。"
              : justSaved.reloadRequired
                ? "等待代理服务重载。"
                : justSaved.strategy === "session-round-robin"
                  ? "点击「开始使用」后再连接。"
                  : testing?.port === recent
                    ? "正在测试，请稍候。"
                    : justSaved.listenerCheck?.state === "online"
                      ? "将代理地址粘贴到应用的代理设置中。"
                      : "点击「测试连接」检查可用性。"}
          </span>
          {justSaved.listenerCheck?.state === "online" && justSaved.protocol !== "SOCKS5" && (
            <button className="link-action" onClick={() => navigate("devices")}>
              接入设备 <ArrowRight />
            </button>
          )}
          <button className="dismiss" aria-label="关闭提示" onClick={() => setRecent(null)}>
            ×
          </button>
        </div>
      )}
      {(!home || ports.length > 0) && (
        <section className="proxies">
          {home ? (
            <header>
              <h2>常用代理</h2>
              {sortControl}
              <button className="link-action" onClick={() => navigate("ports")}>
                查看全部 ({ports.length}) <ArrowRight />
              </button>
            </header>
          ) : (
            <header className="filter-row">
              <label className="search">
                <Icon name="search" />
                <input
                  aria-label="搜索代理"
                  placeholder="搜索名称、端口、地区或节点"
                  value={filters.query}
                  onChange={(e) => setFilters({ ...filters, query: e.target.value })}
                />
              </label>
              {sortControl}
              <button
                className="action-btn"
                aria-expanded={showFilters}
                onClick={() => setShowFilters(!showFilters)}
              >
                <SlidersHorizontal size={17} />
                筛选
                {["country", "provider", "status"].some((k) => filters[k] !== EMPTY_FILTERS[k]) && " · 已选"}
              </button>
              {showFilters && (
                <div className="proxy-filters">
                  <Select
                    ariaLabel="订阅"
                    value={filters.provider}
                    onChange={(provider) => setFilters({ ...filters, provider })}
                  >
                    <option>全部订阅</option>
                    {providers.map((p) => (
                      <option key={p.id}>{p.name}</option>
                    ))}
                  </Select>
                  <Select
                    ariaLabel="地区"
                    value={filters.country}
                    onChange={(country) => setFilters({ ...filters, country })}
                  >
                    <option>全部国家</option>
                    {countries.map((c) => (
                      <option key={c.code} data-region={c.code}>{c.name}</option>
                    ))}
                  </Select>
                  <Select
                    ariaLabel="状态"
                    value={filters.status}
                    onChange={(status) => setFilters({ ...filters, status })}
                  >
                    <option>全部状态</option>
                    <option>已启用</option>
                    <option>已停用</option>
                    <option>节点异常</option>
                  </Select>
                  <button className="link-action" onClick={() => setFilters(EMPTY_FILTERS)}>
                    清空筛选
                  </button>
                </div>
              )}
            </header>
          )}
          {!visible.length && (
            <div className="blank-state">
              {ports.length ? (
                <>
                  没有符合条件的代理{" "}
                  <button className="link-action" onClick={() => setFilters(EMPTY_FILTERS)}>
                    重置筛选
                  </button>
                </>
              ) : nodes.length ? (
                "选择右上角「新建代理」，指定要使用的节点。"
              ) : (
                "请先添加订阅，再创建本地代理。"
              )}
            </div>
          )}
          <div className={visible.length > 5 ? "compact-proxies" : ""}>
            {visible.map((p) => {
              const sources = entrySources.filter(s => p.nodeIds?.some(id => s.nodeIds.includes(id)));
              const current = p.proxySession?.nodeName || p.activeNodeName || p.node?.name;
              const session = p.strategy === "session-round-robin";
              const canTest = p.enabled && (!session || p.proxySession);
              const busy = testing?.port === p.port;
              const detail = p.isGlobal
                ? p.egress?.ip || p.routeName
                : [current, p.nodes.length > 1 && "共 " + p.nodes.length + " 个节点"]
                    .filter(Boolean)
                    .join(" · ");
              return (
                <article className="proxy-row" key={p.id}>
                  <div className="proxy-title">
                    <ProxyMark port={p} />
                    <div>
                      <div className="proxy-name">
                        <strong title={proxyName(p)}>{proxyName(p)}</strong>
                        {!p.isGlobal && (
                          <button title="重命名" aria-label={`重命名代理 ${p.port}`} disabled={locked}
                            onClick={() => setRenameId(p.id)}>
                            <PencilSimple size={15} />
                          </button>
                        )}
                      </div>
                      <code>127.0.0.1:{p.port}</code>
                    </div>
                  </div>
                  <div className="proxy-route">
                    {p.isGlobal ? (
                      <strong title={detail}>{detail}</strong>
                    ) : (
                      <button
                        className="switch-node"
                        title="修改或切换节点"
                        disabled={locked || !!p.proxySession}
                        onClick={() => edit(p)}
                      >
                        <strong>{detail || (p.alias && p.configuredNodeName ? `原节点 · ${p.configuredNodeName}` : "重新选择节点")}</strong>
                        <CaretDown size={14} />
                      </button>
                    )}
                    <small title={[...new Set(p.nodes.map((n) => n.provider))].join("、")}>
                      {p.isGlobal ? "全局路由" : p.strategy === "select" ? "固定节点" : p.strategyMeta?.label}{" "}
                      · {p.protocol}
                      {p.node && " · " + p.node.provider}
                    </small>
                  </div>
                  <ListenerCheck port={p} testing={busy && testing.label} />
                  <div className="proxy-buttons">
                    <ProxyAddressCopy port={p} onNotice={setCopyNotice} />
                    <button
                      disabled={locked || !canTest}
                      className="action-btn"
                      onClick={() => test(p)}
                      title="检查端口并请求出口查询服务"
                    >
                      <Pulse size={17} />
                      {busy ? "测试中" : "测试连接"}
                    </button>
                    {!p.isGlobal && (
                      <Menu label="更多操作" icon={<DotsThree size={20} weight="bold" />}>
                        {!!sources.length && <button onClick={() => setEntry({ port: p, sources })}>查看入口详情</button>}
                        <button disabled={locked} onClick={() => setRenameId(p.id)}>重命名</button>
                        <button disabled={locked || !!p.proxySession} onClick={() => edit(p)}>
                          修改代理 / 切换节点
                        </button>
                        <button disabled={locked || !canTest} onClick={() => test(p, true)}>
                          验证出口分布（8 次）
                        </button>
                        <button
                          className="delete"
                          disabled={locked || !!p.proxySession}
                          onClick={() => remove(p)}
                        >
                          删除代理
                        </button>
                      </Menu>
                    )}
                  </div>
                  {session && p.enabled && (
                    <ProxySessionControl
                      port={p.port}
                      onChange={(proxySession) =>
                        setPorts((cur) =>
                          cur.map((item) =>
                            item.port === p.port
                              ? {
                                  ...item,
                                  proxySession,
                                  listenerCheck:
                                    item.proxySession?.sessionId === proxySession?.sessionId
                                      ? item.listenerCheck
                                      : null,
                                }
                              : item,
                          ),
                        )
                      }
                    />
                  )}
                  {(p.nodeWarning || (!busy && p.listenerCheck?.detail)) && (
                    <div className="row-warning">
                      {p.nodeWarning || p.listenerCheck.detail}
                      {!p.nodeWarning && !p.isGlobal && !p.proxySession && p.listenerCheck?.state === "offline" && (
                        <button className="link-action" disabled={locked} onClick={() => edit(p)}>切换节点</button>
                      )}
                      {p.nodeWarning && p.nodeRepair && (
                        <button className="link-action repair-action" disabled={locked || !!p.proxySession}
                          title={p.proxySession ? "请先结束当前会话" : "仅在原订阅中匹配同名节点"}
                          onClick={() => { setRepairResult(null); setRepairPort(p); }}>
                          {p.nodeRepair.count ? `修复同名节点（${p.nodeRepair.count}）` : "查看匹配结果"}
                        </button>
                      )}
                      {p.nodeWarning ? (
                        <button className="link-action" onClick={() => navigate("subscriptions")}>
                          检查订阅
                        </button>
                      ) : (
                        <button
                          className="link-action"
                          onClick={() => navigate("settings", { section: "system" })}
                        >
                          系统诊断
                        </button>
                      )}
                    </div>
                  )}
                </article>
              );
            })}
          </div>
        </section>
      )}
      {entry && <EntryDialog {...entry} close={() => setEntry(null)} manage={() => { setEntry(null); navigate("subscriptions"); }} />}
      {repairPort && (
        <RepairNodesDialog port={repairPort} refresh={refresh} onClose={() => setRepairPort(null)}
          onRepaired={(result) => {
            setRepairPort(null);
            setRepairResult(result);
            setRecent(null);
            setApplyError("");
            window.scrollTo(0, 0);
          }} />
      )}
      {renaming && (
        <RenameProxyDialog port={renaming} saveAlias={saveAlias} onClose={() => setRenameId(null)} />
      )}
      {drawer.open && (drawer.mode === "new" || selected) && (
        <PortDrawer
          mode={drawer.mode}
          port={selected}
          ports={ports}
          nodes={nodes}
          providers={providers}
          countries={countries}
          applying={applying}
          saveError={applyError}
          onClose={() => {
            if (!applying) {
              setDrawer({ open: false });
              setApplyError("");
            }
          }}
          onSave={save}
        />
      )}
      <PoolVerificationDialog verification={verification} onClose={() => setVerification(null)} />
    </div>
  );
}
