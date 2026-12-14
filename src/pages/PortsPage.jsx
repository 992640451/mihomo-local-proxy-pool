import { useEffect, useMemo, useRef, useState } from "react";
import {
  ArrowRight,
  CaretDown,
  Check,
  Copy,
  DotsThree,
  GlobeHemisphereEast,
  Plus,
  Pulse,
  SlidersHorizontal,
} from "@phosphor-icons/react";
import { apiErrorMessage, apiFetch } from "../api.js";
import { Icon, Select } from "../components/ui.jsx";
import { ProxySessionControl } from "../components/ProxySessionControl.jsx";
import { PortDrawer } from "../components/PortDrawer.jsx";
import { OverviewPage } from "./OverviewPage.jsx";
import {
  connectionSummary,
  dedupePortsByPort,
  enrichPort,
  filterPorts,
  normalizePort,
  proxyAddressesForPort,
  proxyName,
  removePortById,
} from "../domain.js";

const EMPTY_FILTERS = {
  provider: "全部订阅",
  country: "全部国家",
  status: "全部状态",
  query: "",
};
function formatCheckAge(checkedAt) {
  const timestamp = new Date(checkedAt).getTime();
  if (!Number.isFinite(timestamp)) return "已检测";
  const elapsedSeconds = Math.max(0, Math.floor((Date.now() - timestamp) / 1000));
  if (elapsedSeconds < 60) return "刚刚检测";
  if (elapsedSeconds < 3600) return `${Math.floor(elapsedSeconds / 60)} 分钟前`;
  return `${new Date(timestamp).toLocaleTimeString("zh-CN", { hour: "2-digit", minute: "2-digit", hour12: false })} 检测`;
}

async function writeClipboardText(value) {
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(value);
      return;
    }
  } catch {}

  const textarea = document.createElement("textarea");
  textarea.value = value;
  textarea.setAttribute("readonly", "");
  textarea.style.position = "fixed";
  textarea.style.opacity = "0";
  document.body.appendChild(textarea);
  textarea.select();
  const copied = document.execCommand("copy");
  textarea.remove();
  if (!copied) throw new Error("clipboard unavailable");
}

function ProxyAddressCopy({ port, onNotice }) {
  const addresses = proxyAddressesForPort(port);
  const disabled = port.enabled === false;
  const [copiedProtocol, setCopiedProtocol] = useState(null);
  const copiedTimerRef = useRef(null);

  useEffect(() => () => window.clearTimeout(copiedTimerRef.current), []);

  const copy = async (address) => {
    try {
      await writeClipboardText(address.url);
      setCopiedProtocol(address.protocol);
      window.clearTimeout(copiedTimerRef.current);
      copiedTimerRef.current = window.setTimeout(() => setCopiedProtocol(null), 1500);
      const listenerWarning = ["offline", "error"].includes(port.listenerCheck?.state);
      onNotice({
        tone: listenerWarning ? "warning" : "success",
        text: `已复制 ${address.protocol} 代理：${address.url}${listenerWarning ? "（最近一次检测不可连接）" : ""}`,
      });
    } catch {
      onNotice({
        tone: "danger",
        text: `复制失败，请手动复制：${address.url}`,
      });
    }
  };

  return (
    <div className="copy-group">
      <button
        className="action-btn"
        disabled={disabled}
        onClick={() => copy(addresses[0])}
        title={addresses[0].url}
        aria-label={`复制 ${addresses[0].protocol} 代理地址 ${addresses[0].url}`}
      >
        {copiedProtocol ? <Check size={17} /> : <Copy size={17} />}
        {copiedProtocol ? "已复制" : "复制地址"}
      </button>
      {addresses.length > 1 && !disabled && (
        <Menu label="选择复制协议" icon={<CaretDown />}>
          {addresses.map((address) => (
            <button key={address.protocol} onClick={() => copy(address)}>
              复制 {address.protocol} 地址
            </button>
          ))}
        </Menu>
      )}
    </div>
  );
}

function Menu({ label, icon, children }) {
  const [open, setOpen] = useState(false);
  const root = useRef(null);
  useEffect(() => {
    if (!open) return;
    const close = (event) => {
      if (!root.current?.contains(event.target)) setOpen(false);
    };
    document.addEventListener("pointerdown", close);
    document.addEventListener("focusin", close);
    return () => {
      document.removeEventListener("pointerdown", close);
      document.removeEventListener("focusin", close);
    };
  }, [open]);
  return (
    <div
      className="row-menu"
      ref={root}
      onKeyDown={(e) => {
        if (e.key === "Escape") {
          setOpen(false);
          root.current.firstElementChild.focus();
        }
      }}
    >
      <button
        className="action-btn"
        aria-expanded={open}
        aria-label={label}
        title={label}
        onClick={() => setOpen(!open)}
      >
        {icon}
      </button>
      {open && (
        <div className="menu-list" onClick={() => setOpen(false)}>
          {children}
        </div>
      )}
    </div>
  );
}

function Connection({ port, testing }) {
  const check = port.listenerCheck;
  if (testing)
    return (
      <span className="connection busy" role="status">
        {testing}
      </span>
    );
  if (!port.enabled) return <span className="connection">已停用</span>;
  if (port.strategy === "session-round-robin" && !port.proxySession)
    return <span className="connection">等待开始</span>;
  const labels = { online: "连接正常", partial: "连接不稳", offline: "连接失败", error: "测试异常" };
  return (
    <div className="check-info" role="status">
      <span className={`connection ${check?.state || ""}`}>{labels[check?.state] || "待测试"}</span>
      {check && (
        <small title={formatCheckAge(check.checkedAt)}>
          {[check.country, check.latencyMs != null && check.latencyMs + " ms"].filter(Boolean).join(" · ") ||
            formatCheckAge(check.checkedAt)}
        </small>
      )}
    </div>
  );
}

function PoolVerificationDialog({ verification, onClose }) {
  if (!verification) return null;
  const { port, result } = verification;
  return (
    <div
      className="modal-backdrop"
      onMouseDown={(event) => event.target === event.currentTarget && onClose()}
    >
      <section
        className="verification-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby="verification-title"
      >
        <header>
          <div>
            <span className="eyebrow">POOL VERIFICATION</span>
            <h2 id="verification-title">端口 {port} 验证结果</h2>
          </div>
          <button className="icon-button" onClick={onClose} aria-label="关闭">
            <Icon name="close" />
          </button>
        </header>
        <div className="verification-metrics">
          <div>
            <strong>
              {result.successes}/{result.attempts}
            </strong>
            <span>成功连接</span>
          </div>
          <div>
            <strong>{result.uniqueExitCount}</strong>
            <span>唯一出口</span>
          </div>
          <div>
            <strong>{result.failures}</strong>
            <span>失败连接</span>
          </div>
        </div>
        <div className="verification-list">
          {result.distribution.map((exit) => (
            <div className="verification-exit" key={exit.ip}>
              <span className="flag">{exit.flag || "🌐"}</span>
              <div>
                <strong>{exit.ip}</strong>
                <small>
                  {exit.country}
                  {exit.region ? ` · ${exit.region}` : ""}
                </small>
              </div>
              <b>{exit.count} 次</b>
              <span>{exit.averageLatencyMs} ms</span>
            </div>
          ))}
          {!result.distribution.length && <div className="pool-empty">没有检测到可用出口</div>}
        </div>
        {result.failures > 0 && (
          <p className="verification-note">
            有 {result.failures} 次连接失败；可在节点健康状态中继续检查不可用节点。
          </p>
        )}
        <footer>
          <button className="button primary" onClick={onClose}>
            完成
          </button>
        </footer>
      </section>
    </div>
  );
}

async function readResult(path, options) {
  const response = await apiFetch(path, options);
  const data = await response.json();
  if (!response.ok) throw new Error(apiErrorMessage(data, "连接测试失败"));
  return data;
}

function aliasesForBrowser() {
  try {
    return JSON.parse(localStorage.getItem("ppm:aliases")) || {};
  } catch {
    return {};
  }
}

export function PortsPage({ home, ports, setPorts, catalog, runtime, navigate, openCreate }) {
  const { nodes, providers, countries } = catalog;
  const [aliases, setAliases] = useState(aliasesForBrowser);
  const [filters, setFilters] = useState(EMPTY_FILTERS);
  const [drawer, setDrawer] = useState({ open: Boolean(openCreate), mode: "new" });
  const [testing, setTesting] = useState(null);
  const [verification, setVerification] = useState(null);
  const [deleting, setDeleting] = useState(null);
  const [applying, setApplying] = useState(false);
  const [applyError, setApplyError] = useState("");
  const [copyNotice, setCopyNotice] = useState(null);
  const [recent, setRecent] = useState(null);
  const justSaved = ports.find((p) => p.port === recent);
  const [showFilters, setShowFilters] = useState(false);
  const byId = useMemo(() => new Map(nodes.map((node) => [node.id, node])), [nodes]);
  const enriched = useMemo(
    () => ports.map((p) => enrichPort({ ...p, alias: aliases[p.port] }, byId)),
    [ports, aliases, byId],
  );
  const selected = enriched.find((p) => p.id === drawer.id);
  const visible = useMemo(() => {
    const priority = (p) =>
      p.port === recent ? 0 : p.nodeWarning || p.listenerCheck?.detail ? 1 : p.isGlobal ? 3 : 2;
    if (!home)
      return filterPorts(enriched, filters, nodes).sort(
        (a, b) => Number(b.port === recent) - Number(a.port === recent),
      );
    return [...enriched].sort((a, b) => priority(a) - priority(b)).slice(0, 5);
  }, [home, enriched, filters, nodes, recent]);
  const create = () => {
    if (!nodes.length) return navigate("subscriptions");
    setApplyError("");
    setDrawer({ open: true, mode: "new" });
  };
  const edit = (p) => {
    setApplyError("");
    setDrawer({ open: true, mode: "edit", id: p.id });
  };
  const saveAlias = (port, name) => {
    const next = { ...aliases };
    if (name?.trim()) next[port] = name.trim();
    else delete next[port];
    setAliases(next);
    try {
      localStorage.setItem("ppm:aliases", JSON.stringify(next));
    } catch {
      setApplyError("当前浏览器无法保存别名");
    }
  };
  useEffect(() => {
    if (!copyNotice) return undefined;
    const timer = window.setTimeout(() => setCopyNotice(null), 2600);
    return () => window.clearTimeout(timer);
  }, [copyNotice]);
  const save = async (rawDraft, browserBinding, checkAfterSave) => {
    const draft = normalizePort(rawDraft);
    setApplying(true);
    setApplyError("");
    try {
      const response = await apiFetch(`/ports/${draft.port}`, {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          nodeId: draft.nodeId,
          nodeIds: draft.nodeIds,
          strategy: draft.strategy,
          strategyOptions: draft.strategyOptions,
          protocol: draft.protocol,
          enabled: draft.enabled,
        }),
      });
      const result = await response.json();
      if (!response.ok) throw new Error(apiErrorMessage(result, "端口配置应用失败"));
      if (draft.strategy === "session-round-robin" && browserBinding?.dirId) {
        const bindingResponse = await apiFetch(`/browser/roxy/bindings/${draft.port}`, {
          method: "PUT",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify(browserBinding),
        });
        const bindingResult = await bindingResponse.json();
        if (!bindingResponse.ok) throw new Error(apiErrorMessage(bindingResult, "Roxy 窗口绑定失败"));
      } else if (browserBinding === null || draft.strategy !== "session-round-robin") {
        const bindingResponse = await apiFetch(`/browser/roxy/bindings/${draft.port}`, { method: "DELETE" });
        if (!bindingResponse.ok)
          throw new Error(apiErrorMessage(await bindingResponse.json(), "Roxy 窗口解绑失败"));
      }
      const applied = {
        ...draft,
        ...result,
        activeNodeName: null,
        activeNodeId: null,
        id:
          drawer.mode === "edit"
            ? drawer.id
            : `${result.embeddedCore ? "embedded" : "mihomo"}-listener-${draft.port}`,
        managedBy: result.embeddedCore ? "embedded-mihomo" : "mihomo",
        routeName: result.routeName || result.proxy,
        listenerName: `ppm-${draft.port}`,
        listenerCheck: null,
        lastChecked: result.reloaded ? "已写入并重载" : "已写入，等待核心重载",
      };
      setPorts((cur) =>
        dedupePortsByPort(
          drawer.mode === "edit" ? cur.map((p) => (p.id === drawer.id ? applied : p)) : [...cur, applied],
        ),
      );
      saveAlias(draft.port, draft.alias);
      setFilters(EMPTY_FILTERS);
      window.scrollTo(0, 0);
      setRecent(draft.port);
      setDrawer({ open: false });
      if (checkAfterSave && !testing && result.reloaded !== false) {
        void test(applied);
      }
    } catch (error) {
      setApplyError(error.message);
    } finally {
      setApplying(false);
    }
  };
  const test = async (port, detailed = false) => {
    const url = "/ports/" + port.port;
    const progress = (label) => setTesting({ port: port.port, label });
    const update = (listenerCheck, patch = {}) => {
      setPorts((current) =>
        current.map((item) =>
          item.port === port.port && item.proxySession?.sessionId === port.proxySession?.sessionId
            ? {
                ...item,
                ...patch,
                listenerCheck: {
                  ...listenerCheck,
                  checkedAt: listenerCheck.checkedAt || new Date().toISOString(),
                },
              }
            : item,
        ),
      );
    };
    setApplyError("");
    progress("检查端口…");
    try {
      const listener = await readResult(url + "/test");
      if (!listener.open) {
        update({
          state: "offline",
          detail: "本地端口没有响应。请检查代理是否启用，或在设置中运行系统诊断。",
        });
        return;
      }
      progress("验证出口…");
      if (port.isGlobal) {
        const egress = await readResult(url + "/egress");
        update({ state: "online", country: egress.country, latencyMs: egress.latencyMs }, { egress });
        return;
      }
      const result = await readResult(url + "/verify", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ attempts: detailed ? 8 : 2 }),
      });
      const status =
        port.managedBy === "embedded-mihomo" ? await readResult(url + "/status").catch(() => null) : null;
      update(
        connectionSummary(result),
        status ? { activeNodeId: status.activeNodeId, activeNodeName: status.activeNodeName } : {},
      );
      if (detailed) setVerification({ port: port.port, result });
    } catch (error) {
      update({ state: "error", detail: error.message });
    } finally {
      setTesting(null);
    }
  };
  const remove = async (p) => {
    if (!window.confirm(`确定删除端口 ${p.port} 的代理配置吗？`)) return;
    setDeleting(p.id);
    setApplyError("");
    try {
      if (["mihomo", "embedded-mihomo"].includes(p.managedBy)) {
        const result = await readResult(`/ports/${p.port}`, { method: "DELETE" });
        if (!result.removed) throw new Error("该端口不是可删除的监听配置");
      }
      saveAlias(p.port, "");
      setPorts((cur) => removePortById(cur, p.id));
    } catch (error) {
      setApplyError(error.message);
    } finally {
      setDeleting(null);
    }
  };
  const locked = !!testing || applying || !!deleting;
  return (
    <div className="page-stack proxy-page">
      {home ? (
        <OverviewPage {...{ ports: enriched, nodes, providers, countries, create, navigate, runtime }} />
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
                      <option key={c.code}>{c.name}</option>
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
                    <span className="region-mark">
                      {p.node?.code && p.node.code.length === 2 ? (
                        p.node.code
                      ) : (
                        <GlobeHemisphereEast size={23} />
                      )}
                    </span>
                    <div>
                      <strong title={proxyName(p)}>{proxyName(p)}</strong>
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
                        <strong>{detail || "未关联节点"}</strong>
                        <CaretDown size={14} />
                      </button>
                    )}
                    <small title={[...new Set(p.nodes.map((n) => n.provider))].join("、")}>
                      {p.isGlobal ? "全局路由" : p.strategy === "select" ? "固定节点" : p.strategyMeta?.label}{" "}
                      · {p.protocol}
                      {p.node && " · " + p.node.provider}
                    </small>
                  </div>
                  <Connection port={p} testing={busy && testing.label} />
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
