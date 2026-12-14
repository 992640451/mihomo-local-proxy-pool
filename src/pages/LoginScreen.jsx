import { useState } from "react";
import { apiFetch } from "../api.js";
import { Icon } from "../components/ui.jsx";
import { BrandMark } from "../components/BrandMark.jsx";

export function LoginScreen({ onLogin }) {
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
