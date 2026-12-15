import { useEffect, useMemo, useState } from "react";
import {
  CaretDown,
  ChartLine,
  ClockCounterClockwise,
  Desktop,
  GearSix,
  House,
  LinkSimple,
  Moon,
  SignOut,
  SlidersHorizontal,
  Stack,
  Sun,
  Devices,
} from "@phosphor-icons/react";
import { apiFetch } from "./api.js";
import { Icon } from "./components/ui.jsx";
import { useCatalog } from "./hooks/useCatalog.js";
import { useProxyAliases } from "./hooks/useProxyAliases.js";
import { LogsPage } from "./pages/LogsPage.jsx";
import { PortsPage } from "./pages/PortsPage.jsx";
import { SubscriptionsPage } from "./pages/SubscriptionsPage.jsx";
import { SettingsPage } from "./pages/SettingsPage.jsx";
import { UpdateCenter } from "./components/UpdateCenter.jsx";
import { NodesPage } from "./pages/NodesPage.jsx";
import { ObservabilityPage } from "./pages/ObservabilityPage.jsx";
import { DevicesPage } from "./pages/DevicesPage.jsx";
import { BrandMark } from "./components/BrandMark.jsx";
import { Clock } from "./components/Clock.jsx";
import { LoginScreen } from "./pages/LoginScreen.jsx";
import { enrichPorts, restoreListeners } from "./domain.js";

const mainNavigation = [
  ["overview", "首页", House],
  ["ports", "我的代理", Stack],
  ["subscriptions", "订阅与节点", LinkSimple],
  ["devices", "设备接入", Devices],
  ["settings", "设置", GearSix],
];
const tools = [
  ["observability", "运行监控", ChartLine],
  ["logs", "操作记录", ClockCounterClockwise],
];
const pages = [...mainNavigation, ...tools, ["nodes", "节点列表"]];
const themes = { system: ["跟随系统", Desktop], light: ["浅色", Sun], dark: ["深色", Moon] };

function Appearance() {
  const [theme, setTheme] = useState(localStorage.getItem("ppm:theme") || "system");
  const Symbol = themes[theme]?.[1] || Desktop;
  return (
    <label className="theme-choice">
      <Symbol size={18} />
      <select
        aria-label="外观主题"
        value={theme}
        onChange={(e) => {
          setTheme(e.target.value);
          localStorage.setItem("ppm:theme", e.target.value);
          document.documentElement.dataset.theme = e.target.value;
        }}
      >
        {Object.entries(themes).map(([id, [name]]) => (
          <option value={id} key={id}>
            {name}
          </option>
        ))}
      </select>
    </label>
  );
}

export default function App() {
  const [authenticated, setAuthenticated] = useState(null),
    [active, setActive] = useState(() => {
      const page = new URLSearchParams(window.location.search).get("page");
      return pages.some(([id]) => id === page) ? page : "overview";
    });
  useEffect(() => {
    const page =
      authenticated === false
        ? "登录"
        : authenticated === true
          ? pages.find(([id]) => id === active)?.[1]
          : null;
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
  if (!authenticated) return <LoginScreen onLogin={() => setAuthenticated(true)} />;
  return (
    <Clock>
      <Workspace active={active} setActive={setActive} logout={logout} />
    </Clock>
  );
}

function Workspace({ active, setActive, logout }) {
  const { loading, catalog, runtime, error, refresh } = useCatalog();
  const [advanced, setAdvanced] = useState(tools.some(([id]) => id === active));
  const [destination, setDestination] = useState(() => ({
    section: active === "devices" ? new URLSearchParams(location.search).get("section") : undefined,
  }));
  const navigate = (page, options = {}) => {
    setDestination(options);
    setActive(page);
    const url = new URL(location.href);
    url.searchParams.set("page", page);
    if (page === "devices" && options.section) url.searchParams.set("section", options.section);
    else url.searchParams.delete("section");
    history.replaceState(null, "", url);
    window.scrollTo(0, 0);
  };
  const [ports, setPorts] = useState([]);
  const { aliases, saveAlias } = useProxyAliases();
  const displayPorts = useMemo(
    () => enrichPorts(ports.map((port) => ({ ...port, alias: aliases[port.port] })), catalog?.nodes),
    [ports, aliases, catalog],
  );
  const [refreshSeconds, setRefreshSecondsState] = useState(() =>
    Number(localStorage.getItem("ppm:refreshSeconds") || 0),
  );
  useEffect(() => {
    if (catalog) setPorts((previous) => restoreListeners(catalog.listeners || [], previous));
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
  const library = active === "nodes" || active === "subscriptions";
  const navigationButton = ([id, label, Symbol]) => {
    const current = active === id || (id === "subscriptions" && library);
    return (
      <button key={id} aria-current={current ? "page" : undefined} onClick={() => navigate(id)}>
        <Symbol size={20} weight={current ? "fill" : "regular"} />
        {label}
        {id === "ports" && ports.length > 0 && <b>{ports.length}</b>}
      </button>
    );
  };
  return (
    <div className="manager" data-app="proxy-port-manager">
      <header className="app-bar">
        <div className="app-brand">
          <BrandMark />
          代理端口管理
        </div>
        <span className={error ? "service failed" : "service"}>{error ? "刷新失败" : "管理服务正常"}</span>
        <div className="app-actions">
          <Appearance />
          <button disabled={loading} className="bar-action" title="刷新" aria-label="刷新" onClick={refresh}>
            <Icon name="refresh" />
          </button>
          <button className="bar-action" onClick={logout} aria-label="退出登录" title="退出登录">
            <SignOut size={18} />
            <span>退出登录</span>
          </button>
        </div>
      </header>
      <aside className="rail">
        <nav aria-label="主导航">
          {mainNavigation.map(navigationButton)}
          <button className="tools-toggle" aria-expanded={advanced} onClick={() => setAdvanced(!advanced)}>
            <SlidersHorizontal size={20} />
            高级工具
            <CaretDown size={14} />
          </button>
          {advanced && tools.map(navigationButton)}
        </nav>
        <div className="sidebar-foot">
          <UpdateCenter version={runtime.appVersion} />
        </div>
      </aside>
      <main className="workspace">
        {library && (
          <div className="library-switch">
            <button aria-pressed={active === "subscriptions"} onClick={() => navigate("subscriptions")}>
              订阅管理
            </button>
            <button aria-pressed={active === "nodes"} onClick={() => navigate("nodes")}>
              节点列表 ({catalog.nodes.length})
            </button>
          </div>
        )}
        {(active === "overview" || active === "ports") && (
          <PortsPage
            home={active === "overview"}
            ports={displayPorts}
            {...{ setPorts, catalog, navigate, saveAlias, refresh }}
            openCreate={destination.create}
            runtime={runtime}
          />
        )}
        {active === "subscriptions" && (
          <SubscriptionsPage
            catalog={catalog}
            refresh={refresh}
            createProxy={() => navigate("ports", { create: true })}
          />
        )}
        {active === "nodes" && <NodesPage catalog={catalog} />}
        {active === "devices" && <DevicesPage section={destination.section} ports={displayPorts} navigate={navigate} />}
        {active === "observability" && <ObservabilityPage />}
        {active === "logs" && <LogsPage />}
        {active === "settings" && (
          <SettingsPage
            initialSection={destination.section}
            runtime={runtime}
            refreshSeconds={refreshSeconds}
            setRefreshSeconds={setRefreshSeconds}
            onRecovered={async () => {
              setPorts([]);
              await refresh();
            }}
          />
        )}
      </main>
      {error && (
        <div className="toast danger" role="alert">
          {error}
        </div>
      )}
    </div>
  );
}
