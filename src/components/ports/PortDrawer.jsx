import { useEffect, useMemo, useRef, useState } from "react";
import { Icon, Select } from "../ui.jsx";
import { RegionFlag } from "../RegionFlag.jsx";
import { RoxyPortBinding } from "../RoxyPortBinding.jsx";
import {
  PORT_STRATEGIES,
  changeSelection,
  mergeSelectedNodeIds,
  nextAvailablePort,
  normalizePort,
  proxyName,
  reorderPortNode,
  validatePortDraft,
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
  applying,
  saveError,
}) {
  const source = normalizePort(
    mode === "edit" && port
      ? port
      : {
          port: nextAvailablePort(ports) ?? "",
          protocol: "Mixed",
          nodeIds: [],
          strategy: "select",
          enabled: true,
        },
  );
  const dialog = useRef(null);
  useEffect(() => {
    const modal = dialog.current;
    modal.showModal();
    modal.querySelector(".search input")?.focus();
    return () => modal.close();
  }, []);
  const [automatic, setAutomatic] = useState(mode === "new");
  const [checkAfterSave, setCheckAfterSave] = useState(mode === "new");
  const [draft, setDraft] = useState(source);
  const [roxyBinding, setRoxyBinding] = useState(undefined);
  const [provider, setProvider] = useState("全部订阅"),
    [country, setCountry] = useState("全部国家"),
    [query, setQuery] = useState(""),
    [error, setError] = useState("");
  const nodesById = useMemo(() => new Map(nodes.map((node) => [node.id, node])), [nodes]);
  const selectedNodes = draft.nodeIds.map((id) => {
    const node = nodesById.get(id);
    if (node) return node;
    const old = port?.nodeRepair?.entries.find((entry) => entry.id === id);
    return { id, name: old?.name || "失效节点", unavailable: true, reason: old?.reason };
  });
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
  const visibleSelectedCount = visibleIds.reduce((count, id) => count + Number(selectedIdSet.has(id)), 0);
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
    setDraft((current) => changeSelection(current, transform(current.nodeIds), automatic));
    setError("");
  };
  const fixedNode = mode === "edit" && !automatic && draft.strategy === "select" && draft.nodeIds.length <= 1;
  const canTest = draft.enabled && draft.strategy !== "session-round-robin";
  const toggleNode = (nodeId) =>
    updateNodeIds((current) =>
      current.includes(nodeId)
        ? current.filter((id) => id !== nodeId)
        : fixedNode
          ? [nodeId]
          : [...current, nodeId],
    );
  const moveNode = (nodeId, direction) =>
    updateNodeIds((current) => reorderPortNode(current, nodeId, direction));
  const selectAllVisible = () => updateNodeIds((current) => mergeSelectedNodeIds(current, visibleIds));
  const clearAllNodes = () => updateNodeIds(() => []);
  const option = (key, value) => update({ strategyOptions: { ...draft.strategyOptions, [key]: value } });
  const needsMore =
    draft.nodeIds.length > 0 && draft.nodeIds.length < PORT_STRATEGIES[draft.strategy].minNodes;
  const submit = () => {
    const message = validatePortDraft(draft, ports, mode === "edit" ? port.id : null);
    if (message) return setError(message);
    onSave(normalizePort({ ...draft, port: Number(draft.port) }), roxyBinding, canTest && checkAfterSave);
  };
  return (
    <dialog
      className="drawer pool-drawer"
      ref={dialog}
      aria-label={mode === "new" ? "新建代理" : "修改代理"}
      onCancel={(event) => {
        event.preventDefault();
        onClose();
      }}
    >
      <div className="drawer-head">
        <div>
          <h2>{mode === "edit" ? "修改代理" : "新建代理"}</h2>
        </div>
        <button className="icon-button" onClick={onClose} aria-label="关闭">
          <Icon name="close" />
        </button>
      </div>
      <div className="drawer-scroll">
        <section className="drawer-section">
          <div className="section-title">
            <div>
              <h3>{fixedNode ? "选择节点 · 点击替换" : "选择节点"}</h3>
            </div>
            <div className="section-title-actions">
              <span className="section-count">{visible.length} 个</span>
              <button
                type="button"
                className="bulk-icon-button"
                data-state={visibleSelectionState}
                disabled={!visible.length || visibleSelectionState === "all"}
                onClick={selectAllVisible}
                aria-label={visibleSelectionState === "all" ? "当前结果已全选" : "全选当前结果"}
                title={visibleSelectionState === "all" ? "当前结果已全选" : "全选当前结果"}
              >
                <SelectionBoxIcon state={visibleSelectionState} /> 全选
              </button>
            </div>
          </div>
          <div className="node-filters">
            <Select ariaLabel="筛选订阅" value={provider} onChange={setProvider}>
              <option>全部订阅</option>
              {providers.map((p) => (
                <option key={p.id}>{p.name}</option>
              ))}
            </Select>
            <Select ariaLabel="筛选地区" value={country} onChange={setCountry}>
              <option>全部国家</option>
              {countries.map((c) => (
                <option key={c.code} data-region={c.code}>{c.name}</option>
              ))}
            </Select>
          </div>
          <label className="search small">
            <Icon name="search" />
            <input
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              aria-label="搜索节点"
              placeholder="搜索节点名称"
            />
          </label>
          <div className="node-list">
            {!visible.length && <div className="pool-empty">没有匹配节点，请调整筛选条件</div>}
            {visible.map((node) => {
              const selected = selectedIdSet.has(node.id);
              return (
                <button
                  type="button"
                  className={`node-option ${selected ? "selected" : ""}`}
                  aria-pressed={selected}
                  key={node.id}
                  onClick={() => toggleNode(node.id)}
                >
                  <span className="checkbox">
                    <Icon name="check" size={11} />
                  </span>
                  <RegionFlag code={node.code} />
                  <span className="node-copy">
                    <strong>{node.name}</strong>
                    <small>
                      {node.provider} · {node.country}
                    </small>
                  </span>
                  {selected && <span className="picked-index">#{selectedIndexById.get(node.id) + 1}</span>}
                </button>
              );
            })}
          </div>
        </section>
        {selectedNodes.length > 0 && (
          <section className="drawer-section selected-pool">
            <div className="section-title">
              <div>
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
            <div className="pool-order">
              {selectedNodes.map((node, index) => (
                <div className={`pool-node${node.unavailable ? " unavailable" : ""}`} key={node.id}>
                  <b>{index === 0 ? "主" : index}</b>
                  {node.unavailable ? <span className="flag">!</span> : <RegionFlag code={node.code} />}
                  <span className="node-copy">
                    <strong>{node.name}</strong>
                    <small>
                      {node.unavailable
                        ? node.reason || "已不在当前有效订阅中"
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
                    <button type="button" onClick={() => toggleNode(node.id)} aria-label="移除">
                      ×
                    </button>
                  </span>
                </div>
              ))}
            </div>
          </section>
        )}
        <details className="advanced-options">
          <summary>
            高级设置 <small>端口、协议、策略与健康检查</small>
          </summary>
          <label className="field alias-field">
            代理名称（仅此浏览器）
            <input
              maxLength={36}
              value={draft.alias || ""}
              placeholder={proxyName({ nodes: selectedNodes })}
              onChange={(e) => update({ alias: e.target.value })}
            />
          </label>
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
                <Select ariaLabel="代理协议" value={draft.protocol} onChange={(protocol) => update({ protocol })}>
                  <option>Mixed</option>
                  <option>HTTP</option>
                  <option>SOCKS5</option>
                </Select>
              </label>
            </div>
            <label className="toggle-row">
              <span>
                <strong>启用配置</strong>
                <small>关闭后应用将无法连接此端口</small>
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
                <h3>节点使用方式</h3>
              </div>
              <button
                className="link-action"
                disabled={automatic}
                onClick={() => {
                  setAutomatic(true);
                  update({ strategy: draft.nodeIds.length > 1 ? "fallback" : "select" });
                }}
              >
                {automatic ? "按节点数量自动选择" : "恢复自动选择"}
              </button>
            </div>
            <div className="strategy-grid">
              {Object.entries(PORT_STRATEGIES).map(([id, meta]) => (
                <button
                  type="button"
                  className={`strategy-card ${draft.strategy === id ? "selected" : ""}`}
                  key={id}
                  aria-pressed={draft.strategy === id}
                  onClick={() => {
                    setAutomatic(false);
                    update({ strategy: id });
                  }}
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
                      onChange={(e) => option("intervalSeconds", Number(e.target.value))}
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
              {draft.strategy !== "session-round-robin" && (
                <div className="field-row compact">
                  <label className="field">
                    <span>最大失败次数</span>
                    <input
                      type="number"
                      min="1"
                      max="20"
                      value={draft.strategyOptions.maxFailedTimes}
                      onChange={(e) => option("maxFailedTimes", Number(e.target.value))}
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
                        onChange={(e) => option("toleranceMs", Number(e.target.value))}
                      />
                    </label>
                  )}
                </div>
              )}
              {draft.strategy === "session-round-robin" && (
                <small>
                  仅开始新会话时检查并选择节点。一个配置文件使用一个端口；会话内故障不自动换点。仅支持受管内置
                  Mihomo。
                </small>
              )}
              {draft.strategy === "fallback" && <small>节点将按所选顺序检查；切换对新建连接生效。</small>}
            </section>
          )}
          {draft.strategy === "session-round-robin" && (
            <RoxyPortBinding port={Number(draft.port)} value={roxyBinding} onChange={setRoxyBinding} />
          )}
        </details>
      </div>
      {canTest && (
        <label className="check-after-save">
          <input
            type="checkbox"
            checked={checkAfterSave}
            onChange={(event) => setCheckAfterSave(event.target.checked)}
          />
          保存后测试连接（会请求外部出口查询服务）
        </label>
      )}
      <div className="draft-summary" aria-live="polite">
        <strong>
          {draft.port || "未分配端口"} · {draft.protocol}
        </strong>
        <span>
          {draft.enabled
            ? draft.nodeIds.length +
              " 个节点 · " +
              (automatic && !draft.nodeIds.length
                ? "自动选择策略"
                : draft.strategy === "select"
                  ? "固定节点"
                  : PORT_STRATEGIES[draft.strategy].label)
            : "已停用"}
        </span>
      </div>
      {needsMore && (
        <div className="form-error">
          此策略至少需要 {PORT_STRATEGIES[draft.strategy].minNodes} 个节点。
          <button
            className="link-action"
            onClick={() => {
              setAutomatic(true);
              update({ strategy: "select" });
            }}
          >
            改用固定节点
          </button>
        </div>
      )}
      {(error || saveError) && (
        <div role="alert" className="form-error">
          {error || saveError}
        </div>
      )}
      <div className="drawer-footer">
        <button disabled={applying} className="button ghost" onClick={onClose}>
          取消
        </button>
        <button
          className="button primary"
          onClick={submit}
          disabled={applying || !draft.nodeIds.length || needsMore || !!unavailableNodeCount}
        >
          <Icon name="check" />
          {applying ? "保存中…" : mode === "new" ? "创建代理" : "保存修改"}
        </button>
      </div>
    </dialog>
  );
}
