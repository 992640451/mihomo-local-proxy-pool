import { useEffect, useRef, useState } from "react";
import { apiErrorMessage, apiFetch } from "../api.js";

function time(value) {
  return new Date(value).toLocaleString("zh-CN", { hour12: false });
}

export function EntrySyncPanel({ id, disabled }) {
  const [sync, setSync] = useState(null);
  const [error, setError] = useState("");
  const [actionError, setActionError] = useState("");
  const [pending, setPending] = useState(false);
  const sequence = useRef(0);
  const path = "/ziyoumao/entries/" + encodeURIComponent(id);

  useEffect(() => {
    if (pending) return;
    let timer;
    const version = ++sequence.current;
    async function refresh() {
      let busy = false;
      try {
        const response = await apiFetch(path);
        const result = await response.json();
        if (!response.ok) throw new Error(apiErrorMessage(result));
        if (version !== sequence.current) return;
        setSync(result.sync);
        setError("");
        busy = result.sync?.busy;
      } catch {
        if (version === sequence.current) setError("暂时无法读取入口状态。");
      }
      if (version === sequence.current) timer = setTimeout(refresh, busy ? 3000 : 30000);
    }
    refresh();
    return () => {
      ++sequence.current;
      clearTimeout(timer);
    };
  }, [path, pending]);

  async function change(data) {
    ++sequence.current;
    setPending(true);
    setActionError("");
    try {
      const response = await apiFetch(path, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(data),
      });
      const result = await response.json();
      if (!response.ok) throw new Error(apiErrorMessage(result));
      setSync(result.sync);
    } catch (cause) {
      setActionError(cause.message);
    } finally {
      setPending(false);
    }
  }

  if (!sync) return error && <p role="alert">{error}</p>;
  const busy = pending || sync.busy;
  const covered = sync.details.filter(entry => entry.address).length;
  const message = !sync.supported ? "本机未连接 Windows 桥接，仅可复测已有缓存。"
    : !sync.enabled ? "已暂停自动同步，继续使用现有入口。"
    : sync.message || "每分钟检查一次本机客户端连接。";

  return (
    <section className="entry-sync" aria-label="入口 IP 同步">
      <div className="entry-sync-head">
        <label>
          <input type="checkbox" checked={sync.supported && sync.enabled} disabled={disabled || busy || !sync.supported}
            onChange={e => change({ enabled: e.target.checked })} />
          入口 IP 自动同步
        </label>
        <button type="button" className="button ghost" disabled={disabled || busy || (!sync.supported && !covered)}
          onClick={() => change({ action: "sync" })}>
          {busy ? "检查中…" : sync.supported ? "立即同步" : "复测缓存"}
        </button>
      </div>
      <div className="entry-sync-message" role="status">{actionError || error || message}</div>
      <details>
        <summary>入口详情 · 已缓存 {covered} / {sync.details.length}</summary>
        {sync.checkedAt && <div>上次检查 {time(sync.checkedAt)}</div>}
        {sync.details.map(entry => (
          <div key={entry.host} className="entry-sync-host">
            <span>{entry.host} · {entry.count} 个节点</span>
            <span className="mono">{entry.address || (entry.standby ? "已有备用地址" : "待识别")}</span>
            {entry.address && <small>{entry.verifiedAt ? "已验证 " + time(entry.verifiedAt) : "沿用本机配置"}
              {entry.standby && " · 备用地址已就绪"}</small>}
          </div>
        ))}
      </details>
    </section>
  );
}
