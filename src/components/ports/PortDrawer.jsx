import { useMemo, useState } from "react";
import { Icon, Select } from "../ui.jsx";
import { RoxyPortBinding } from "../RoxyPortBinding.jsx";
import {
  PORT_STRATEGIES, mergeSelectedNodeIds, nextAvailablePort,
  normalizePort, reorderPortNode, validatePortDraft,
} from "../../domain.js";

function SelectionBoxIcon({ state = "none", clear = false, size = 16 }) {
  return (
    <svg
      className="selection-box-icon"
      width={size}
      height={size}
      viewBox="0 0 18 18"
      fill="none"
      stroke="currentColor"
      strokeWidth="1.6"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
    >
      <rect x="2.5" y="2.5" width="13" height="13" rx="1.5" />
      {clear ? (
        <>
          <path d="m6.2 6.2 5.6 5.6" />
          <path d="m11.8 6.2-5.6 5.6" />
        </>
      ) : state === "all" ? (
        <path d="m5.5 9 2.3 2.3 4.8-5" />
      ) : state === "partial" ? (
        <path d="M5.5 9h7" />
      ) : null}
    </svg>
  );
}

export function PortDrawer({
  mode,
  port,
  ports,
  nodes,
  providers,
  countries,
  onClose,
  onSave,
}) {
  const source = normalizePort(
    mode === "edit" && port
      ? port
      : {
          port: nextAvailablePort(ports) ?? "",
          protocol: "Mixed",
          nodeIds: [],
          strategy: "fallback",
          enabled: true,
        },
  );
  const [draft, setDraft] = useState(source);
  const [roxyBinding, setRoxyBinding] = useState(undefined);
  const [provider, setProvider] = useState("全部订阅"),
    [country, setCountry] = useState("全部国家"),
    [query, setQuery] = useState(""),
    [error, setError] = useState("");
  const nodesById = useMemo(
    () => new Map(nodes.map((node) => [node.id, node])),
    [nodes],
  );
  const selectedNodes = draft.nodeIds.map((id) =>
    nodesById.get(id) || { id, name: "失效节点", unavailable: true },
  );
  const unavailableNodeCount = selectedNodes.filter((node) => node.unavailable).length;
  const selectedIdSet = useMemo(() => new Set(draft.nodeIds), [draft.nodeIds]);
  const selectedIndexById = useMemo(
    () => new Map(draft.nodeIds.map((id, index) => [id, index])),
    [draft.nodeIds],
  );
  const visible = useMemo(() => {
    const normalizedQuery = query.trim().toLowerCase();
    return nodes.filter(
      (n) =>
        (provider === "全部订阅" || n.provider === provider) &&
        (country === "全部国家" || n.country === country) &&
        (!normalizedQuery || n.name.toLowerCase().includes(normalizedQuery)),
    );
  }, [nodes, provider, country, query]);
  const visibleIds = useMemo(() => visible.map((node) => node.id), [visible]);
  const visibleSelectedCount = visibleIds.reduce(
    (count, id) => count + Number(selectedIdSet.has(id)),
    0,
  );
  const visibleSelectionState = !visibleSelectedCount
    ? "none"
    : visibleSelectedCount === visibleIds.length
      ? "all"
      : "partial";
  const update = (patch) => {
    setDraft((current) => normalizePort({ ...current, ...patch }));
    setError("");
  };
  const updateNodeIds = (transform) => {
    setDraft((current) =>
      normalizePort({ ...current, nodeIds: transform(current.nodeIds) }),
    );
    setError("");
  };
  const toggleNode = (nodeId) =>
    updateNodeIds((current) =>
      current.includes(nodeId)
        ? current.filter((id) => id !== nodeId)
        : [...current, nodeId],
    );
  const moveNode = (nodeId, direction) =>
    updateNodeIds((current) => reorderPortNode(current, nodeId, direction));
  const selectAllVisible = () =>
    updateNodeIds((current) => mergeSelectedNodeIds(current, visibleIds));
  const clearAllNodes = () => updateNodeIds(() => []);
  const option = (key, value) =>
    update({ strategyOptions: { ...draft.strategyOptions, [key]: value } });
  const submit = () => {
    const message = validatePortDraft(
      draft,
      ports,
      mode === "edit" ? port.id : null,
    );
    if (message) return setError(message);
    onSave(normalizePort({ ...draft, port: Number(draft.port) }), roxyBinding);
  };
  return (
    <aside className="drawer pool-drawer">
      <div className="drawer-head">
        <div>
          <span className="eyebrow">PORT POOL</span>
          <h2>{mode === "edit" ? "修改代理端口" : "新建代理端口"}</h2>
        </div>
        <button className="icon-button" onClick={onClose} aria-label="关闭">
          <Icon name="close" />
        </button>
      </div>
      <div className="drawer-scroll">
        <section className="drawer-section">
          <div className="field-row">
            <label className="field">
              <span>端口</span>
              <input
                disabled={mode === "edit"}
                value={draft.port}
                onChange={(e) => update({ port: e.target.value })}
              />
            </label>
            <label className="field">
              <span>协议</span>
              <Select
                value={draft.protocol}
                onChange={(protocol) => update({ protocol })}
              >
                <option>Mixed</option>
                <option>HTTP</option>
                <option>SOCKS5</option>
              </Select>
            </label>
          </div>
          <label className="toggle-row">
            <span>
              <strong>启用配置</strong>
              <small>标记该端口为启用</small>
            </span>
            <input
              type="checkbox"
              checked={draft.enabled}
              onChange={(e) => update({ enabled: e.target.checked })}
            />
            <i />
          </label>
        </section>
        <section className="drawer-section">
          <div className="section-title">
            <div>
              <span className="eyebrow">ROUTE STRATEGY</span>
              <h3>节点使用方式</h3>
            </div>
          </div>
          <div className="strategy-grid">
            {Object.entries(PORT_STRATEGIES).map(([id, meta]) => (
              <button
                type="button"
                className={`strategy-card ${draft.strategy === id ? "selected" : ""}`}
                key={id}
                onClick={() => update({ strategy: id })}
              >
                <strong>{meta.label}</strong>
                <small>{meta.description}</small>
              </button>
            ))}
          </div>
        </section>
        {draft.strategy !== "select" && (
          <section className="drawer-section strategy-options">
            <div className="section-title">
              <div>
                <span className="eyebrow">HEALTH CHECK</span>
                <h3>健康检查</h3>
              </div>
            </div>
            <label className="field wide">
              <span>检测地址</span>
              <input
                value={draft.strategyOptions.healthCheckUrl}
                onChange={(e) => option("healthCheckUrl", e.target.value)}
              />
            </label>
            <div className="field-row compact">
              {draft.strategy !== "session-round-robin" && (
              <label className="field">
                <span>周期（秒）</span>
                <input
                  type="number"
                  min="10"
                  max="86400"
                  value={draft.strategyOptions.intervalSeconds}
                  onChange={(e) =>
                    option("intervalSeconds", Number(e.target.value))
                  }
                />
              </label>
              )}
              <label className="field">
                <span>超时（毫秒）</span>
                <input
                  type="number"
                  min="500"
                  max="60000"
                  value={draft.strategyOptions.timeoutMs}
                  onChange={(e) => option("timeoutMs", Number(e.target.value))}
                />
              </label>
            </div>
            {draft.strategy !== "session-round-robin" && <div className="field-row compact">
              <label className="field">
                <span>最大失败次数</span>
                <input
                  type="number"
                  min="1"
                  max="20"
                  value={draft.strategyOptions.maxFailedTimes}
                  onChange={(e) =>
                    option("maxFailedTimes", Number(e.target.value))
                  }
                />
              </label>
              {draft.strategy === "url-test" && (
                <label className="field">
                  <span>切换容差（毫秒）</span>
                  <input
                    type="number"
                    min="0"
                    max="5000"
                    value={draft.strategyOptions.toleranceMs}
                    onChange={(e) =>
                      option("toleranceMs", Number(e.target.value))
                    }
                  />
                </label>
              )}
            </div>}
            {draft.strategy === "session-round-robin" && <small>仅开始新会话时检查并选择节点。一个配置文件使用一个端口；会话内故障不自动换点。仅支持受管内置 Mihomo。</small>}
            {draft.strategy === "fallback" && (
              <small>节点将按下方顺序检查；切换对新建连接生效。</small>
            )}
          </section>
        )}
        {draft.strategy === "session-round-robin" && <RoxyPortBinding port={Number(draft.port)} value={roxyBinding} onChange={setRoxyBinding} />}
        <section className="drawer-section selected-pool">
          <div className="section-title">
            <div>
              <span className="eyebrow">SELECTED POOL</span>
              <h3>已选择节点</h3>
            </div>
            <div className="section-title-actions">
              <span className="section-count">{selectedNodes.length} 个</span>
              <button
                type="button"
                className="bulk-icon-button clear"
                disabled={!draft.nodeIds.length}
                onClick={clearAllNodes}
                aria-label="取消全部选择"
                title="取消全部选择"
              >
                <SelectionBoxIcon clear />
              </button>
            </div>
          </div>
          {unavailableNodeCount > 0 && (
            <div className="node-warning-panel" role="status">
              <strong>{unavailableNodeCount} 个关联节点已失效</strong>
              <p>这些节点已不在当前有效订阅中。可移除后重新选择节点；保存前不会更改现有端口配置。</p>
              <button
                type="button"
                className="text-button"
                onClick={() => updateNodeIds((ids) => ids.filter((id) => nodesById.has(id)))}
              >
                移除失效节点
              </button>
            </div>
          )}
          {selectedNodes.length ? (
            <div className="pool-order">
              {selectedNodes.map((node, index) => (
                <div className={`pool-node${node.unavailable ? " unavailable" : ""}`} key={node.id}>
                  <b>{index === 0 ? "主" : index}</b>
                  <span className="flag">{node.unavailable ? "!" : node.flag}</span>
                  <span className="node-copy">
                    <strong>{node.name}</strong>
                    <small>
                      {node.unavailable
                        ? "已不在当前有效订阅中"
                        : `${index === 0 ? "当前首选" : "备用/候选"} · ${node.country}`}
                    </small>
                  </span>
                  <span className="order-actions">
                    <button
                      type="button"
                      disabled={!index}
                      onClick={() => moveNode(node.id, -1)}
                      aria-label="上移"
                    >
                      ↑
                    </button>
                    <button
                      type="button"
                      disabled={index === selectedNodes.length - 1}
                      onClick={() => moveNode(node.id, 1)}
                      aria-label="下移"
                    >
                      ↓
                    </button>
                    <button
                      type="button"
                      onClick={() => toggleNode(node.id)}
                      aria-label="移除"
                    >
                      ×
                    </button>
                  </span>
                </div>
              ))}
            </div>
          ) : (
            <div className="pool-empty">从下方目录选择一个或多个节点</div>
          )}
        </section>
        <section className="drawer-section">
          <div className="section-title">
            <div>
              <span className="eyebrow">ROUTE TARGETS</span>
              <h3>选择订阅节点</h3>
            </div>
            <div className="section-title-actions">
              <span className="section-count">{visible.length} 个</span>
              <button
                type="button"
                className="bulk-icon-button"
                data-state={visibleSelectionState}
                disabled={!visible.length || visibleSelectionState === "all"}
                onClick={selectAllVisible}
                aria-label={
                  visibleSelectionState === "all"
                    ? "当前结果已全选"
                    : "全选当前结果"
                }
                title={
                  visibleSelectionState === "all"
                    ? "当前结果已全选"
                    : "全选当前结果"
                }
              >
                <SelectionBoxIcon state={visibleSelectionState} />
              </button>
            </div>
          </div>
          <div className="node-filters">
            <Select value={provider} onChange={setProvider}>
              <option>全部订阅</option>
              {providers.map((p) => (
                <option key={p.id}>{p.name}</option>
              ))}
            </Select>
            <Select value={country} onChange={setCountry}>
              <option>全部国家</option>
              {countries.map((c) => (
                <option key={c.code}>{c.name}</option>
              ))}
            </Select>
          </div>
          <label className="search small">
            <Icon name="search" />
            <input
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder="搜索节点"
            />
          </label>
          <div className="node-list">
            {visible.map((node) => {
              const selected = selectedIdSet.has(node.id);
              return (
                <button
                  type="button"
                  className={`node-option ${selected ? "selected" : ""}`}
                  key={node.id}
                  onClick={() => toggleNode(node.id)}
                >
                  <span className="checkbox">
                    <Icon name="check" size={11} />
                  </span>
                  <span className="flag">{node.flag}</span>
                  <span className="node-copy">
                    <strong>{node.name}</strong>
                    <small>
                      {node.provider} · {node.country}
                    </small>
                  </span>
                  {selected && (
                    <span className="picked-index">
                      #{selectedIndexById.get(node.id) + 1}
                    </span>
                  )}
                </button>
              );
            })}
          </div>
        </section>
      </div>
      {error && <div className="form-error">{error}</div>}
      <div className="drawer-footer">
        <button className="button ghost" onClick={onClose}>
          取消
        </button>
        <button className="button primary" onClick={submit}>
          <Icon name="check" />
          保存配置
        </button>
      </div>
    </aside>
  );
}
