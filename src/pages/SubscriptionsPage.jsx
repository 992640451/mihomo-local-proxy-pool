import { useRef, useState } from "react";
import { Code, Desktop, LinkSimple } from "@phosphor-icons/react";
import { isZiyoumaoAddress } from "../../shared/ziyoumao.js";
import { ZiyoumaoSource, CopyZiyoumaoAddress } from "../components/ZiyoumaoSource.jsx";
import { EntrySyncPanel } from "../components/EntrySyncPanel.jsx";
import { useSubscriptions } from "../hooks/useSubscriptions.js";
import { Icon, PageHead, Select } from "../components/ui.jsx";

const importMethods = [
  ["url", "订阅 URL", LinkSimple],
  ["yaml", "粘贴 YAML", Code],
  ["ziyoumao", "第三方代理软件", Desktop],
];

export function SubscriptionsPage({ catalog, refresh, createProxy }) {
  const {
    imported,
    hasInput,
    suggestedName,
    items,
    mode,
    setMode,
    form,
    setForm,
    busy,
    message,
    preview,
    setPreview,
    editing,
    setEditing,
    doPreview,
    create,
    openSettings,
    saveSettings,
    refreshAll,
    refreshOne,
    finishZiyoumao,
    updated,
    remove,
  } = useSubscriptions(refresh);
  const formatTime = (value) =>
    value ? new Date(value).toLocaleString("zh-CN", { hour12: false }) : "尚未成功";
  const [target, setTarget] = useState(null);
  const panel = useRef(null);
  const updateAddress = (item) => {
    setTarget(item);
    setMode("ziyoumao");
    setPreview(null);
    panel.current.open = true;
    panel.current.scrollIntoView({ block: "start" });
  };
  const extraSettings = (
    <details className="subscription-extra">
      <summary>更多设置 · 名称、更新频率与优先级</summary>
      <div className="subscription-form">
        <label>
          <span>名称</span>
          <input
            value={form.name}
            onChange={(e) => setForm({ ...form, name: e.target.value })}
            placeholder={mode === "ziyoumao" ? "第三方代理软件" : suggestedName}
          />
        </label>
        <label>
          <span>自动更新频率</span>
          <Select
            ariaLabel="自动更新频率"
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
  );
  return (
    <div className="page-stack">
      <PageHead
        eyebrow="NATIVE SUBSCRIPTIONS"
        title="订阅管理"
        description="通过订阅链接、Mihomo / Clash 配置或第三方代理软件导入节点。"
        action={
          items.some((item) => item.sourceType === "url") && (
            <button className="button ghost" disabled={Boolean(busy)} onClick={refreshAll}>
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
      {updated && <div className="next-step" role="status">已更新「{updated}」的订阅地址和节点。</div>}
      <details ref={panel} open={!items.length && !imported} className="data-card subscription-import">
        <summary>{target ? "重新获取第三方订阅" : "添加订阅"}</summary>
        <div className="import-methods" role="group" aria-label="导入方式">
          {importMethods.map(([id, label, Symbol]) => (
            <button type="button" key={id} aria-pressed={mode === id} disabled={Boolean(busy)}
              onClick={() => {
                if (id === mode) return;
                setMode(id);
                setTarget(null);
                setPreview(null);
              }}>
              <Symbol size={18} weight="duotone" aria-hidden="true" />
              {label}
            </button>
          ))}
        </div>
        {mode === "ziyoumao" ? (
          <ZiyoumaoSource
            key={target?.id || "new"}
            target={target}
            settings={{ name: form.name.trim() || "第三方代理软件", priority: form.priority, refreshIntervalSeconds: form.refreshIntervalSeconds }}
            cancel={() => setTarget(null)}
            onSaved={async () => {
              await finishZiyoumao(target);
              setTarget(null);
              panel.current.open = false;
            }}
          >
            {extraSettings}
          </ZiyoumaoSource>
        ) : (
          <>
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
              {extraSettings}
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
          </>
        )}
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
            {item.sourceType === "url" && isZiyoumaoAddress(item.url) && (
              <>
                <EntrySyncPanel key={item.updatedAt} id={item.id} disabled={!item.enabled || Boolean(busy)} />
                <div className="ziyoumao-card">
                  <button className="button ghost" disabled={Boolean(busy)} onClick={() => updateAddress(item)}>
                    重新获取地址
                  </button>
                  <CopyZiyoumaoAddress id={item.id} />
                </div>
              </>
            )}
            <div className="subscription-actions">
              <button className="button ghost" disabled={Boolean(busy)} onClick={() => openSettings(item)}>
                设置
              </button>
              <button
                className="button ghost"
                disabled={Boolean(busy) || item.sourceType !== "url"}
                onClick={() => refreshOne(item.id)}
              >
                {busy === `refresh-${item.id}` ? "刷新中…" : "刷新"}
              </button>
              <button
                className="button danger"
                disabled={Boolean(busy)}
                onClick={() => {
                  const confirmed = window.confirm(
                    `删除订阅“${item.name}”及其全部节点？\n\n` +
                    "将从所有代理池移除这些节点，删除清空的代理池并释放端口。其他订阅的节点会保留。\n" +
                    "只剩一个节点的代理池将改为固定使用该节点，会话轮换池还会停用。\n\n" +
                    "将自动断开受影响的设备、结束关联的浏览器会话并解绑，浏览器窗口会保留。离线设备上线后继续恢复原设置。"
                  );
                  if (confirmed) remove(item.id);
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
                  ariaLabel="刷新周期"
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
