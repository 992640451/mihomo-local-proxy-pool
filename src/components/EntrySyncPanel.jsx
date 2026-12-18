import { useEffect, useRef, useState } from "react";
import { apiErrorMessage, apiFetch } from "../api.js";
import "./EntrySyncPanel.css";

const states = {
  disabled: "订阅已停用",
  unsupported: "采集需要 Windows 本机服务或已接入的 Windows 桥接。",
  upgrade: "请重启或更新 Windows 桥接。",
  bridgeOffline: "Windows 桥接暂时不可用，恢复后自动重试。",
  missing: "未找到第三方代理软件的用户数据。",
  unmatched: "未能确认当前账号或客户端内核，请核对订阅和客户端。",
  install: "等待在第三方代理软件中导入并应用测速脚本。",
  installed: "已检测到匹配的测速脚本。",
  conflict: "客户端已有其他覆写。为保留原配置，请勿直接替换。",
  outdated: "脚本与当前计划不一致，请重新下载并应用。",
  unreadable: "无法读取客户端配置，请检查当前 Windows 用户和数据目录。",
  cacheError: "观察缓存不可读，已停止写入。",
  starting: "采集器正在启动",
  offline: "等待第三方代理软件启动，可保持未连接并最小化。",
  connected: "检测到客户端正在监听端口，已暂停采集。",
  ambiguous: "检测到多个客户端或内核，已暂停采集。",
  burst: "检测到集中测速，等待流量稳定后重新校准。",
  samplerError: "采集器暂不可用，正在重试。",
  error: "本轮观察失败，保留已有记录并自动重试。",
};
const speeds = [["quiet", "低频", 180], ["balanced", "均衡", 60], ["fast", "快速", 15]];
const time = value => new Date(value).toLocaleString("zh-CN", { hour12: false });
const endpoint = id => "/ziyoumao/entries/" + encodeURIComponent(id);

async function request(path, data) {
  const response = await apiFetch(path, data ? {
    method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(data),
  } : {});
  const result = await response.json();
  if (!response.ok) throw new Error(apiErrorMessage(result));
  return result;
}

function useObservation(id) {
  const [sync, setSync] = useState(null);
  const [error, setError] = useState("");
  const [pending, setPending] = useState(false);
  const path = endpoint(id);
  useEffect(() => {
    if (pending) return;
    let timer, cancelled = false;
    async function refresh() {
      try {
        const result = await request(path);
        if (cancelled) return;
        setSync(result.sync);
        setError("");
        if (!result.sync) return;
        timer = setTimeout(refresh, result.sync.enabled ? 10000 : 30000);
      } catch {
        if (!cancelled) {
          setError("暂时无法读取入口状态。");
          timer = setTimeout(refresh, 30000);
        }
      }
    }
    refresh();
    return () => { cancelled = true; clearTimeout(timer); };
  }, [path, pending]);

  async function change(data) {
    setPending(true);
    try { setSync((await request(path, data)).sync); }
    finally { setPending(false); }
  }
  return { sync, error, pending, change };
}

function status(sync) {
  const count = sync.nodes.filter(n => n.interval).length;
  if (sync.issue) return sync.issue;
  if (sync.state === "watching") {
    const verified = sync.nodes.filter(n => n.interval && n.candidates.some(c => c.verified)).length;
    const summary = "已校准 " + sync.ready + "/" + count + " · 已验证 " + verified + " 个节点 · 已跳过 " + sync.skipped + " 次不确定采样";
    if (sync.delayed) return summary + "。部分节点未捕获稳定周期，请核对节点名称和客户端脚本是否生效。";
    return sync.ready < count ? summary + "。首次校准需要至少三个测速周期。" : summary;
  }
  return states[sync.state] || "等待检查";
}

function Records({ sync, ids }) {
  const nodes = sync.nodes.filter(n => ids ? ids.includes(n.id) : n.interval || n.candidates.length);
  return (
    <div className="entry-records">
      {sync.checkedAt && <small>上次检查 {time(sync.checkedAt)}{sync.busy && " · 正在独立验证"}</small>}
      {nodes.map(n => (
        <div className="entry-node" key={n.id}>
          <strong>{n.name}</strong>
          <small>本地 {n.bindings.join("、") || "未绑定"} · 远程 {n.port} · {n.interval ? n.interval + " 秒一次" : "未监控"}</small>
          {!n.candidates.length && <small>暂无本机候选记录</small>}
          {n.candidates.map((c, i) => (
            <div key={i} className="entry-sample">
              <span className="mono">{c.address}</span>
              <span>{c.verified ? "已验证 · " + c.country + " · " + c.latency + " ms" :
                c.failedAt ? "验证失败" : c.verifiedAt ? "已过期" : "待验证"} · 观测 {c.sightings} 次</span>
              <small>最近采集 {time(c.lastSeen)}{c.verified && " · 验证于 " + time(c.verifiedAt)}</small>
            </div>
          ))}
        </div>
      ))}
    </div>
  );
}

export function EntrySyncPanel({ id, disabled }) {
  const { sync, error, pending, change } = useObservation(id);
  const [draft, setDraft] = useState(null);
  const [notice, setNotice] = useState("");
  const [query, setQuery] = useState("");
  if (!sync) return error && <p role="alert">{error}</p>;
  const { speed, extra } = draft || sync;
  const locked = disabled || pending || sync.busy || sync.state === "cacheError";
  const validExtra = extra.filter(key => sync.nodes.some(n => n.id === key));
  const count = sync.nodes.filter(n => n.bindings.length || extra.includes(n.id)).length;
  const dirty = !!draft || validExtra.length !== extra.length;
  const edit = patch => { setDraft({ speed, extra, ...patch }); setNotice(""); };
  const scriptLocked = locked || dirty || !!sync.issue || sync.state === "conflict";

  async function act(data) {
    setNotice("");
    try {
      await change(data);
      if (data.speed) setDraft(null);
      setNotice(data.speed ? "已保存计划，请确认客户端应用了对应版本的脚本。" : "");
    } catch (e) { setNotice(e.message); }
  }

  async function script(copy) {
    try {
      const result = await request(endpoint(id) + "/script?revision=" + sync.revision);
      if (copy) await navigator.clipboard.writeText(result.script);
      else {
        const a = document.createElement("a");
        a.href = URL.createObjectURL(new Blob([result.script], { type: "text/javascript;charset=utf-8" }));
        a.download = "ppm-entry-" + result.revision + ".js";
        a.click();
        setTimeout(() => URL.revokeObjectURL(a.href), 10000);
      }
      setNotice(copy ? "脚本已复制。" : "已生成脚本，请在客户端导入并应用。");
    } catch (e) { setNotice(copy ? "无法复制，请下载脚本或刷新页面。" : e.message); }
  }

  return (
    <section className="entry-sync" aria-label="入口 IP 观察">
      <div className="entry-sync-head">
        <label>
          <input type="checkbox" checked={sync.enabled} disabled={locked || (!sync.enabled && (dirty || !!sync.issue || !sync.supported))}
            onChange={e => act({ enabled: e.target.checked })} />
          入口 IP 观察
        </label>
        <span className="entry-tag">只缓存 · 不切换</span>
      </div>
      <div className="entry-sync-message" role="status">
        {!sync.enabled && "采集已关闭。"}{error || status(sync)}
      </div>
      <details>
        <summary>测速计划与脚本 · {count} 个节点</summary>
        <div className="entry-plan">
          <div className="entry-speeds" role="group" aria-label="测速频率">
            {speeds.map(([key, label, seconds]) => (
              <button type="button" key={key} disabled={locked} aria-pressed={speed === key}
                onClick={() => edit({ speed: key })}>{label} · {seconds}s 起</button>
            ))}
          </div>
          <small>自动包含启用的代理绑定节点。共用远程端口时使用不同周期，最多 6 条线路，总计最多 24 个节点。</small>
          <details>
            <summary>额外监控 · {validExtra.length} 个自选节点</summary>
            <input type="search" aria-label="筛选节点" placeholder="搜索节点名称" value={query} onChange={e => setQuery(e.target.value)} />
            <div className="entry-options">
              {sync.nodes.filter(n => n.name.toLowerCase().includes(query.trim().toLowerCase())).map(n => (
                <label key={n.id}>
                  <input type="checkbox" disabled={locked || !!n.bindings.length} checked={!!n.bindings.length || extra.includes(n.id)}
                    onChange={e => edit({ extra: e.target.checked ? [...extra, n.id] : extra.filter(key => key !== n.id) })} />
                  {n.name} {n.bindings.length ? " · " + n.bindings.join("、") : ""}
                </label>
              ))}
            </div>
          </details>
          {dirty && <div className="entry-actions">
            <button className="button primary" disabled={locked} onClick={() => act({ enabled: sync.enabled, speed, extra: validExtra })}>保存计划</button>
            <button className="button ghost" disabled={locked} onClick={() => setDraft(null)}>取消</button>
          </div>}
          <div className="entry-actions">
            <button className="button ghost" disabled={scriptLocked} onClick={() => script(false)}>下载测速脚本</button>
            <button className="button ghost" disabled={scriptLocked} onClick={() => script(true)}>复制脚本</button>
            {!dirty && sync.revision && <small className="mono">{sync.revision}</small>}
          </div>
          <small>在第三方代理软件的「功能 → 覆写脚本 → 管理脚本」添加脚本，通过「外部获取 → 文件导入」保存并应用。应用前请断开客户端连接，已有其他覆写时请保留原配置。</small>
          <small>开启观察后，客户端可保持未连接并最小化。测速会消耗少量流量。计划变化需重新导入，关闭观察后要停止测速还需在客户端撤销脚本。</small>
        </div>
      </details>
      <div className="entry-sync-head">
        <button type="button" className="button ghost" disabled={locked || dirty} onClick={() => act({ action: "sync" })}>
          {pending || sync.busy ? "检查中…" : sync.enabled ? "检查并复验" : "检查环境"}
        </button>
        <small>仅验证已重复采集的地址</small>
      </div>
      {notice && <div role="status" className="entry-sync-message">{notice}</div>}
      <details>
        <summary>候选入口 · 已缓存 {sync.nodes.reduce((sum, n) => sum + n.candidates.length, 0)} 条</summary>
        <Records sync={sync} />
      </details>
      <details>
        <summary>原有入口映射</summary>
        {sync.details.map(entry => (
          <div key={entry.host} className="entry-sync-host">
            <span>{entry.host} · {entry.count} 个节点</span><span className="mono">{entry.address || "无映射"}</span>
          </div>
        ))}
      </details>
    </section>
  );
}

function PortRecords({ id, ids }) {
  const { sync, error } = useObservation(id);
  if (!sync) return <p>{error || "正在读取…"}</p>;
  return <section><p>{!sync.enabled && "采集已关闭。"}{error || status(sync)}</p><Records sync={sync} ids={ids} /></section>;
}

export function EntryDialog({ port, sources, close, manage }) {
  const ref = useRef(null);
  useEffect(() => {
    const dialog = ref.current;
    dialog.showModal();
    return () => dialog.close();
  }, []);
  return (
    <dialog className="proxy-dialog entry-dialog" ref={ref} aria-label="入口观察详情" onCancel={close}>
      <div className="entry-sync-head">
        <h2>端口 {port.port} · 入口观察</h2>
        <button className="button ghost" onClick={close}>关闭</button>
      </div>
      <p>候选记录仅供观察，不会切换当前代理。</p>
      {sources.map(s => <PortRecords key={s.id} id={s.id} ids={port.nodeIds} />)}
      <button className="button ghost" onClick={manage}>前往订阅管理</button>
    </dialog>
  );
}

export function useEntrySources(nodes) {
  const ids = nodes.map(n => n.id).join(",");
  const [sources, setSources] = useState([]);
  useEffect(() => {
    let cancelled = false;
    request("/ziyoumao/entries").then(data => { if (!cancelled) setSources(data.sources); }).catch(() => {});
    return () => { cancelled = true; };
  }, [ids]);
  return sources;
}
