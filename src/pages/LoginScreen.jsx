import { useState } from "react";
import { apiFetch } from "../api.js";
import { Icon } from "../components/ui.jsx";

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
        throw new Error(
          response.status === 429
            ? "尝试次数过多，请稍后再试"
            : "账号或密码不正确",
        );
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
          <span className="brand-mark">
            <i />
            <i />
            <i />
          </span>
          <div>
            <span className="eyebrow">SECURE ACCESS</span>
            <h1>代理端口管理</h1>
          </div>
        </div>
        <p>请输入账号和密码以读取服务器代理配置。</p>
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
            <input
              type="checkbox"
              checked={remember}
              onChange={(e) => setRemember(e.target.checked)}
            />
            <span className="remember-check">
              <Icon name="check" size={12} />
            </span>
            <span>
              <strong>记住密码</strong>
              <small>在此设备上保持登录 30 天</small>
            </span>
          </label>
          {error && <div className="login-error">{error}</div>}
          <button className="button primary login-submit" disabled={submitting}>
            {submitting ? "校验中…" : "登录"}
          </button>
        </form>
        <small>
          密码不会写入浏览器存储；系统仅保存可随时注销的安全登录凭证
        </small>
      </section>
    </main>
  );
}
