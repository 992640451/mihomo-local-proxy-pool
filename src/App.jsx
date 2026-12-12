import { useEffect, useState } from "react";
import { apiFetch } from "./api.js";
import { Icon } from "./components/ui.jsx";
import { useCatalog } from "./hooks/useCatalog.js";
import { LogsPage } from "./pages/LogsPage.jsx";
import { OverviewPage } from "./pages/OverviewPage.jsx";
import { SettingsPage } from "./pages/SettingsPage.jsx";
import { UpdateCenter } from "./components/UpdateCenter.jsx";
import { NodesPage } from "./pages/NodesPage.jsx";
import { ObservabilityPage } from "./pages/ObservabilityPage.jsx";
import { DevicesPage } from "./pages/DevicesPage.jsx";
import { Clock, ProcessUptime } from "./components/Clock.jsx";
import { LoginScreen } from "./pages/LoginScreen.jsx";
import { PortsPage } from "./pages/PortsPage.jsx";
import { SubscriptionsPage } from "./pages/SubscriptionsPage.jsx";
import { dedupePortsByPort } from "./domain.js";

const NAV_ITEMS = [
  ["overview", "总览", "grid"],
  ["ports", "代理端口", "server"],
  ["devices", "设备接入", "device"],
  ["nodes", "节点", "nodes"],
  ["observability", "可观测性", "activity"],
  ["subscriptions", "订阅", "file"],
  ["logs", "操作记录", "clipboard"],
  ["settings", "系统设置", "settings"],
];

export default function App() {
  const [authenticated, setAuthenticated] = useState(null),
    [active, setActive] = useState(() => {
      const page = new URLSearchParams(window.location.search).get("page");
      return NAV_ITEMS.some(([id]) => id === page) ? page : "overview";
    });
  useEffect(() => {
    const page = authenticated === false
      ? "登录"
      : authenticated === true ? NAV_ITEMS.find(([id]) => id === active)?.[1] : null;
    document.title = `${page ? `${page} · ` : ""}代理端口管理 · Proxy Port Manager`;
  }, [active, authenticated]);
  useEffect(() => {
    let live = true;
    apiFetch("/auth/session")
      .then((response) => {
        if (live) setAuthenticated(response.ok);
      })
      .catch(() => {
        if (live) setAuthenticated(false);
      });
    return () => {
      live = false;
    };
  }, []);
  useEffect(() => {
    const logout = () => setAuthenticated(false);
    window.addEventListener("ppm:unauthorized", logout);
    return () => window.removeEventListener("ppm:unauthorized", logout);
  }, []);
  const logout = async () => {
    try {
      await apiFetch("/auth/logout", { method: "POST" });
    } finally {
      setAuthenticated(false);
    }
  };
  if (authenticated === null)
    return (
      <div className="loading-screen">
        <span className="brand-mark">
          <i />
          <i />
          <i />
        </span>
        <strong>正在恢复登录状态…</strong>
      </div>
    );
  if (!authenticated)
    return <LoginScreen onLogin={() => setAuthenticated(true)} />;
  return (
    <Clock>
      <Workspace active={active} setActive={setActive} logout={logout} />
    </Clock>
  );
}

function Workspace({ active, setActive, logout }) {
  const { loading, catalog, runtime, error, refresh } = useCatalog();
  const [ports, setPorts] = useState([]);
  const [refreshSeconds, setRefreshSecondsState] = useState(() =>
    Number(localStorage.getItem("ppm:refreshSeconds") || 0),
  );
  useEffect(() => {
    if (catalog) setPorts(dedupePortsByPort(catalog.listeners || []));
  }, [catalog]);
  useEffect(() => {
    if (!refreshSeconds) return;
    const id = setInterval(refresh, refreshSeconds * 1000);
    return () => clearInterval(id);
  }, [refreshSeconds, refresh]);
  const setRefreshSeconds = (v) => {
    setRefreshSecondsState(v);
    localStorage.setItem("ppm:refreshSeconds", String(v));
  };
  if (loading && !catalog)
    return (
      <div className="loading-screen">
        <span className="brand-mark">
          <i />
          <i />
          <i />
        </span>
        <strong>正在读取服务状态…</strong>
      </div>
    );
  if (error && !catalog)
    return (
      <div className="loading-screen error-screen">
        <strong>数据读取失败</strong>
        <p>{error}</p>
        <button className="button primary" onClick={refresh}>
          重试
        </button>
      </div>
    );
  const pages = {
    overview: (
      <OverviewPage catalog={catalog} runtime={runtime} ports={ports} />
    ),
    ports: (
      <PortsPage
        ports={ports}
        setPorts={setPorts}
        nodes={catalog.nodes}
        providers={catalog.providers}
        countries={catalog.countries}
        reloadPorts={refresh}
      />
    ),
    nodes: <NodesPage catalog={catalog} />,
    observability: <ObservabilityPage />,
    devices: <DevicesPage />,
    subscriptions: <SubscriptionsPage catalog={catalog} refresh={refresh} />,
    logs: <LogsPage />,
    settings: (
      <SettingsPage
        runtime={runtime}
        refreshSeconds={refreshSeconds}
        setRefreshSeconds={setRefreshSeconds}
        onRecovered={refresh}
      />
    ),
  };
  return (
    <div className="app-shell" data-app="proxy-port-manager">
      <header className="topbar">
        <div className="brand">
          <span className="brand-mark">
            <i />
            <i />
            <i />
          </span>
          <strong>代理端口管理</strong>
          <span className="version">CONFIG / LIVE</span>
        </div>
        <div className="system-strip">
          <span>
            <i className="status-dot" />
            配置服务正常
          </span>
          <span>
            服务运行&nbsp; <ProcessUptime runtime={runtime} />
          </span>
          <span>
            订阅&nbsp; {catalog.providers.length} · 节点&nbsp;{" "}
            {catalog.nodes.length} · 国家/地区&nbsp; {catalog.countries.length}
          </span>
        </div>
        <div className="topbar-actions">
          <button className="text-button" onClick={logout}>
            退出登录
          </button>
          <button
            className="icon-button refresh"
            onClick={refresh}
            aria-label="刷新"
          >
            <Icon name="refresh" />
          </button>
        </div>
      </header>
      <aside className="sidebar">
        <nav>
          {NAV_ITEMS.map(([id, label, icon]) => (
            <button
              key={id}
              aria-label={label}
              className={active === id ? "active" : ""}
              onClick={() => setActive(id)}
            >
              <Icon name={icon} />
              <span>{label}</span>
              {id === "ports" && <b>{ports.length}</b>}
            </button>
          ))}
        </nav>
        <div className="sidebar-foot">
          <UpdateCenter version={runtime.appVersion} />
        </div>
      </aside>
      <main className="workspace">{pages[active]}</main>
      {error && (
        <div className="toast danger">
          <span>!</span>
          {error}
        </div>
      )}
    </div>
  );
}
