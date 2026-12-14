import { useEffect, useState } from "react";
import {
  CaretDown,
  ChartLine,
  ClockCounterClockwise,
  Desktop,
  GearSix,
  House,
  LinkSimple,
  Moon,
  PlugsConnected,
  SignOut,
  SlidersHorizontal,
  Stack,
  Sun,
  Devices,
} from "@phosphor-icons/react";
import { apiFetch } from "./api.js";
import { Icon } from "./components/ui.jsx";
import { useCatalog } from "./hooks/useCatalog.js";
import { LogsPage } from "./pages/LogsPage.jsx";
import { PortsPage } from "./pages/PortsPage.jsx";
import { SubscriptionsPage } from "./pages/SubscriptionsPage.jsx";
import { SettingsPage } from "./pages/SettingsPage.jsx";
import { UpdateCenter } from "./components/UpdateCenter.jsx";
import { NodesPage } from "./pages/NodesPage.jsx";
import { ObservabilityPage } from "./pages/ObservabilityPage.jsx";
import { DevicesPage } from "./pages/DevicesPage.jsx";
import { restoreListeners } from "./domain.js";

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

function BrandMark() {
  return (
    <span className="app-logo">
      <PlugsConnected weight="bold" size={23} />
    </span>
  );
}

function LoginScreen({ onLogin }) {
  const [username, setUsername] = useState(""),
    [password, setPassword] = useState(""),
    [remember, setRemember] = useState(true),
    [error, setError] = useState(""),
    [submitting, setSubmitting] = useState(false);
  const submit = async (event) => {
    event.preventDefault();
    setSubmitting(true);
    setError("");
    try {
      const response = await apiFetch("/auth/login", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ username, password, remember }),
      });
      if (!response.ok)
        throw new Error(response.status === 429 ? "尝试次数过多，请稍后再试" : "账号或密码不正确");
      onLogin();
    } catch (e) {
      setError(e.message);
    } finally {
      setSubmitting(false);
    }
  };
  return (
    <main className="login-screen">
      <section className="login-card">
        <div className="login-brand">
          <BrandMark />
          <div>
            <span className="eyebrow">SECURE ACCESS</span>
            <h1>代理端口管理</h1>
          </div>
        </div>
        <p>使用启动管理器时提供的账号和密码登录。</p>
        <form onSubmit={submit}>
          <label className="login-field">
            <span>账号</span>
            <input
              autoFocus
              autoComplete="username"
              value={username}
              onChange={(e) => setUsername(e.target.value)}
              required
            />
          </label>
          <label className="login-field">
            <span>密码</span>
            <input
              type="password"
              autoComplete="current-password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              required
            />
          </label>
          <label className="remember-row">
            <input type="checkbox" checked={remember} onChange={(e) => setRemember(e.target.checked)} />
            <span className="remember-check">
              <Icon name="check" size={12} />
            </span>
            <span>
              <strong>保持登录</strong>
              <small>在此设备上保持登录 30 天</small>
            </span>
          </label>
          {error && <div className="login-error">{error}</div>}
          <button className="button primary login-submit" disabled={submitting}>
            {submitting ? "校验中…" : "登录"}
          </button>
        </form>
        <small>可随时退出登录，管理器不会保存你的明文密码。</small>
      </section>
    </main>
  );
}

export default function App() {
  const [authenticated, setAuthenticated] = useState(null);
  const { loading, catalog, runtime, error, refresh } = useCatalog(authenticated === true);
  const [active, setActive] = useState(() => {
    const page = new URLSearchParams(location.search).get("page");
    return pages.some(([id]) => id === page) ? page : "overview";
  });
  const [advanced, setAdvanced] = useState(tools.some(([id]) => id === active));
  const [destination, setDestination] = useState({});
  const [ports, setPorts] = useState([]);
  const [refreshSeconds, setRefreshSecondsState] = useState(() =>
    Number(localStorage.getItem("ppm:refreshSeconds") || 0),
  );
  const [tick, setTick] = useState(0);
  const navigate = (page, options = {}) => {
    setDestination(options);
    setActive(page);
    const url = new URL(location.href);
    url.searchParams.set("page", page);
    history.replaceState(null, "", url);
    window.scrollTo(0, 0);
  };
  useEffect(() => {
    const page = authenticated === false ? "登录" : pages.find(([id]) => id === active)?.[1];
    document.title = page + " · 代理端口管理";
  }, [active, authenticated]);
  useEffect(() => {
    if (catalog) {
      setPorts((previous) => restoreListeners(catalog.listeners || [], previous));
      setTick(0);
    }
  }, [catalog]);
  useEffect(() => {
    if (!refreshSeconds) return;
    const id = setInterval(refresh, refreshSeconds * 1000);
    return () => clearInterval(id);
  }, [refreshSeconds, refresh]);
  useEffect(() => {
    const id = setInterval(() => setTick((v) => v + 1), 1000);
    return () => clearInterval(id);
  }, []);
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
    const logout = () => {
      setAuthenticated(false);
      setPorts([]);
    };
    window.addEventListener("ppm:unauthorized", logout);
    return () => window.removeEventListener("ppm:unauthorized", logout);
  }, []);
  const setRefreshSeconds = (v) => {
    setRefreshSecondsState(v);
    localStorage.setItem("ppm:refreshSeconds", String(v));
  };
  const logout = async () => {
    try {
      await apiFetch("/auth/logout", { method: "POST" });
    } finally {
      setAuthenticated(false);
      setPorts([]);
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
  const liveRuntime = {
    ...runtime,
    processUptimeSeconds: (runtime?.processUptimeSeconds || 0) + tick,
  };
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
            {...{ ports, setPorts, catalog, navigate }}
            openCreate={destination.create}
            runtime={liveRuntime}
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
        {active === "devices" && <DevicesPage />}
        {active === "observability" && <ObservabilityPage />}
        {active === "logs" && <LogsPage />}
        {active === "settings" && (
          <SettingsPage
            initialSection={destination.section}
            runtime={liveRuntime}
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
