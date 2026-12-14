import { useCallback, useEffect, useState } from "react";
import { apiErrorMessage, apiFetch } from "../api.js";
import { Icon, PageHead, Select } from "../components/ui.jsx";

export function SubscriptionsPage({ catalog, refresh, createProxy }) {
  const [items, setItems] = useState([]),
    [mode, setMode] = useState("url"),
    [form, setForm] = useState({
      name: "",
      url: "",
      content: "",
      priority: 0,
      refreshIntervalSeconds: 3600,
    }),
    [busy, setBusy] = useState(""),
    [message, setMessage] = useState(""),
    [preview, setPreview] = useState(null),
    [editing, setEditing] = useState(null);
  const [imported, setImported] = useState(false);
  const hasInput = !!(mode === "url" ? form.url : form.content).trim();
  let index = 1;
  while (items.some((item) => item.name === "订阅 " + index)) index++;
  const suggestedName = "订阅 " + index;
  const load = useCallback(async () => {
    const response = await apiFetch("/subscriptions");
    const data = await response.json();
    if (!response.ok) throw new Error(apiErrorMessage(data, "订阅列表读取失败"));
    setItems(data.subscriptions || []);
  }, []);
  useEffect(() => {
    load().catch((error) => setMessage(error.message));
  }, [load]);
  const run = async (key, action) => {
    setBusy(key);
    setMessage("");
    setImported(false);
    try {
      await action();
    } catch (error) {
      setMessage(error.message);
    } finally {
      await Promise.allSettled([load(), refresh()]);
      setBusy("");
    }
  };
  const request = async (path, options) => {
    const response = await apiFetch(path, options),
      data = response.status === 204 ? null : await response.json();
    if (!response.ok) throw new Error(apiErrorMessage(data));
    return data;
  };
  const body = () => ({
    name: form.name.trim() || suggestedName,
    priority: Number(form.priority),
    refreshIntervalSeconds: Number(form.refreshIntervalSeconds),
    ...(mode === "url" ? { url: form.url.trim() } : { content: form.content }),
  });
  const doPreview = () =>
    run("preview", async () =>
      setPreview(
        await request("/subscriptions/preview", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify(body()),
        }),
      ),
    );
  const create = () =>
    run("create", async () => {
      await request("/subscriptions", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body()),
      });
      setImported(true);
      setForm({
        name: "",
        url: "",
        content: "",
        priority: 0,
        refreshIntervalSeconds: 3600,
      });
      setPreview(null);
    });
  const openSettings = (item) =>
    setEditing({
      id: item.id,
      sourceType: item.sourceType,
      name: item.name,
      priority: item.priority || 0,
      enabled: item.enabled,
      refreshIntervalSeconds: item.refreshIntervalSeconds,
      url: "",
      maskedUrl: item.url,
    });
  const saveSettings = async (event) => {
    event.preventDefault();
    setBusy(`edit-${editing.id}`);
    setMessage("");
    try {
      const patch = {
        name: editing.name,
        priority: Number(editing.priority),
        enabled: editing.enabled,
        refreshIntervalSeconds: Number(editing.refreshIntervalSeconds),
      };
      if (editing.sourceType === "url" && editing.url.trim()) patch.url = editing.url.trim();
      await request(`/subscriptions/${editing.id}`, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(patch),
      });
      setEditing(null);
    } catch (error) {
      setMessage(error.message);
    } finally {
      await Promise.allSettled([load(), refresh()]);
      setBusy("");
    }
  };
  const formatTime = (value) =>
    value ? new Date(value).toLocaleString("zh-CN", { hour12: false }) : "尚未成功";
  return (
    <div className="page-stack">
      <PageHead
        eyebrow="NATIVE SUBSCRIPTIONS"
        title="订阅管理"
        description="从服务商复制订阅链接，或直接粘贴 Mihomo / Clash 配置。"
        action={
          items.some((item) => item.sourceType === "url") && (
            <button
              className="button ghost"
              disabled={Boolean(busy)}
              onClick={() => run("all", () => request("/subscriptions/refresh-all", { method: "POST" }))}
            >
              <Icon name="refresh" />
              {busy === "all" ? "刷新中…" : "刷新全部"}
            </button>
          )
        }
      />
      {message && (
        <div className="subscription-message" role="alert">
          {message}
        </div>
      )}
      {imported && !busy && (
        <div className="next-step" role="status">
          {catalog.nodes.length ? (
            <>
              订阅已导入，可以选择节点创建代理了。
              <button className="button primary" onClick={createProxy}>
                新建代理
              </button>
            </>
          ) : (
            "已导入，请检查订阅中是否包含可用节点。"
          )}
        </div>
      )}
      <details open={!items.length && !imported} className="data-card subscription-import">
        <summary>添加订阅</summary>
        <div className="subscription-import-head">
          <strong>导入方式</strong>
          <Select
            ariaLabel="导入方式"
            value={mode}
            onChange={(value) => {
              setMode(value);
              setPreview(null);
            }}
          >
            <option value="url">订阅 URL</option>
            <option value="yaml">粘贴 YAML</option>
          </Select>
        </div>
        <div className="subscription-form">
          {mode === "url" ? (
            <label className="wide">
              <span>订阅 URL</span>
              <input
                value={form.url}
                onChange={(e) => {
                  setPreview(null);
                  setForm({ ...form, url: e.target.value });
                }}
                placeholder="https://example.com/subscription?token=…"
              />
            </label>
          ) : (
            <label className="wide">
              <span>Mihomo / Clash YAML</span>
              <textarea
                value={form.content}
                onChange={(e) => {
                  setPreview(null);
                  setForm({ ...form, content: e.target.value });
                }}
                placeholder="proxies:&#10;  - name: …"
              />
            </label>
          )}
          <details className="subscription-extra">
            <summary>更多设置 · 名称、更新频率与优先级</summary>
            <div className="subscription-form">
              <label>
                <span>名称</span>
                <input
                  value={form.name}
                  onChange={(e) => setForm({ ...form, name: e.target.value })}
                  placeholder={suggestedName}
                />
              </label>
              <label>
                <span>自动更新频率</span>
                <Select
                  value={String(form.refreshIntervalSeconds)}
                  onChange={(value) => setForm({ ...form, refreshIntervalSeconds: Number(value) })}
                >
                  <option value="900">15 分钟</option>
                  <option value="3600">1 小时</option>
                  <option value="21600">6 小时</option>
                  <option value="86400">24 小时</option>
                </Select>
              </label>
              <label>
                <span>优先级</span>
                <input
                  type="number"
                  min="-10000"
                  max="10000"
                  value={form.priority}
                  onChange={(e) => setForm({ ...form, priority: e.target.value })}
                />
              </label>
            </div>
          </details>
        </div>
        {preview && (
          <div className="subscription-preview">
            <strong>解析成功：{preview.nodeCount} 个节点</strong>
            <span>{preview.sample.map((item) => item.name).join("、")}</span>
          </div>
        )}
        <div className="subscription-actions">
          <button className="button ghost" disabled={Boolean(busy) || !hasInput} onClick={doPreview}>
            {busy === "preview" ? "解析中…" : "预览解析"}
          </button>
          <button className="button primary" disabled={Boolean(busy) || !hasInput} onClick={create}>
            {busy === "create" ? "导入中…" : "导入订阅"}
          </button>
        </div>
      </details>
      <div className="subscription-grid">
        {items.map((item) => (
          <article
            className={`data-card subscription-card ${item.lastError ? "has-error" : ""}`}
            key={item.id}
          >
            <div className="subscription-card-head">
              <span className="eyebrow">
                {item.sourceType.toUpperCase()} / {item.id.slice(0, 8)}
              </span>
              <div className="subscription-badges">
                <span className="priority-pill">优先级 {item.priority || 0}</span>
                <span className={`status-pill ${item.enabled ? "online" : "offline"}`}>
                  {item.enabled ? "已启用" : "已停用"}
                </span>
              </div>
            </div>
            <h2>{item.name}</h2>
            <strong className="big-number">{item.nodeCount}</strong>
            <span> 个节点</span>
            <p className="mono path-text">
              {item.url || "本地粘贴内容"}
              <br />
              上次成功：{formatTime(item.lastSuccessAt)}
              <br />
              刷新周期：{Math.round(item.refreshIntervalSeconds / 60)} 分钟
            </p>
            {item.lastError && <p className="subscription-error">{item.lastError}</p>}
            <div className="subscription-actions">
              <button className="button ghost" disabled={Boolean(busy)} onClick={() => openSettings(item)}>
                设置
              </button>
              <button
                className="button ghost"
                disabled={Boolean(busy) || item.sourceType !== "url"}
                onClick={() =>
                  run(`refresh-${item.id}`, () =>
                    request(`/subscriptions/${item.id}/refresh`, {
                      method: "POST",
                    }),
                  )
                }
              >
                {busy === `refresh-${item.id}` ? "刷新中…" : "刷新"}
              </button>
              <button
                className="button danger"
                disabled={Boolean(busy)}
                onClick={() => {
                  if (window.confirm(`确定删除订阅“${item.name}”吗？`))
                    run(`delete-${item.id}`, () =>
                      request(`/subscriptions/${item.id}`, {
                        method: "DELETE",
                      }),
                    );
                }}
              >
                删除
              </button>
            </div>
          </article>
        ))}
      </div>
      <details className="data-card">
        <summary>订阅库状态</summary>
        <dl className="detail-list">
          <div>
            <dt>数据源</dt>
            <dd>{catalog.source}</dd>
          </div>
          <div>
            <dt>最后读取</dt>
            <dd>
              {new Date(catalog.updatedAt).toLocaleString("zh-CN", {
                hour12: false,
              })}
            </dd>
          </div>
          <div>
            <dt>节点总数</dt>
            <dd>{catalog.nodes.length}</dd>
          </div>
          <div>
            <dt>国家/地区</dt>
            <dd>{catalog.countries.length}</dd>
          </div>
        </dl>
      </details>
      {editing && (
        <div
          className="modal-backdrop"
          onMouseDown={(event) => {
            if (event.target === event.currentTarget && !busy) setEditing(null);
          }}
        >
          <form className="confirm-dialog subscription-settings-modal" onSubmit={saveSettings}>
            <div className="subscription-settings-head">
              <div>
                <span className="eyebrow">SUBSCRIPTION SETTINGS</span>
                <h2>修改订阅设置</h2>
              </div>
              <button
                type="button"
                className="icon-button"
                onClick={() => setEditing(null)}
                aria-label="关闭"
              >
                <Icon name="close" />
              </button>
            </div>
            <div className="subscription-settings-grid">
              <label>
                <span>订阅名称</span>
                <input
                  required
                  value={editing.name}
                  onChange={(event) => setEditing({ ...editing, name: event.target.value })}
                />
              </label>
              <label>
                <span>优先级（越大越靠前）</span>
                <input
                  required
                  type="number"
                  min="-10000"
                  max="10000"
                  value={editing.priority}
                  onChange={(event) => setEditing({ ...editing, priority: event.target.value })}
                />
              </label>
              <label>
                <span>刷新周期</span>
                <Select
                  value={String(editing.refreshIntervalSeconds)}
                  onChange={(value) =>
                    setEditing({
                      ...editing,
                      refreshIntervalSeconds: Number(value),
                    })
                  }
                >
                  <option value="900">15 分钟</option>
                  <option value="3600">1 小时</option>
                  <option value="21600">6 小时</option>
                  <option value="86400">24 小时</option>
                  <option value="604800">7 天</option>
                </Select>
              </label>
              <label className="subscription-toggle">
                <span>
                  <strong>启用订阅</strong>
                  <small>停用后不再参与目录和定时刷新</small>
                </span>
                <input
                  type="checkbox"
                  checked={editing.enabled}
                  onChange={(event) => setEditing({ ...editing, enabled: event.target.checked })}
                />
              </label>
              {editing.sourceType === "url" && (
                <label className="wide">
                  <span>替换远程 URL（留空保持不变）</span>
                  <input
                    type="url"
                    value={editing.url}
                    onChange={(event) => setEditing({ ...editing, url: event.target.value })}
                    placeholder={editing.maskedUrl || "https://…"}
                  />
                </label>
              )}
            </div>
            <div className="dialog-actions">
              <button
                type="button"
                className="button ghost"
                disabled={Boolean(busy)}
                onClick={() => setEditing(null)}
              >
                取消
              </button>
              <button className="button primary" disabled={Boolean(busy)}>
                {busy === `edit-${editing.id}` ? "保存中…" : "保存设置"}
              </button>
            </div>
          </form>
        </div>
      )}
    </div>
  );
}
