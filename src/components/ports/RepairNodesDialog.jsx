import { CheckCircle, WarningCircle } from "@phosphor-icons/react";
import { useEffect, useRef, useState } from "react";
import { apiErrorMessage, apiFetch } from "../../api.js";
import { proxyName } from "../../domain.js";

export function RepairNodesDialog({ port, onClose, onRepaired, refresh }) {
  const dialog = useRef(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const { entries, count, revision } = port.nodeRepair;
  useEffect(() => {
    const modal = dialog.current;
    modal.showModal();
    return () => modal.close();
  }, []);

  async function repair() {
    setBusy(true);
    try {
      const response = await apiFetch(`/ports/${port.port}/repair`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ revision }),
      });
      const result = await response.json();
      if (!response.ok) throw new Error(apiErrorMessage(result, "同名节点修复失败"));
      await refresh();
      onRepaired(result);
    } catch (cause) {
      setError(cause.message);
      setBusy(false);
      void refresh();
    }
  }

  return (
    <dialog ref={dialog} className="proxy-dialog repair-dialog" aria-labelledby="repair-title"
      onCancel={(event) => { event.preventDefault(); if (!busy) onClose(); }}>
      <header>
        <h2 id="repair-title">修复同名节点</h2>
        <p>{proxyName(port)} · 端口 {port.port}</p>
      </header>
      <p>仅匹配原订阅中名称完全相同且唯一的有效节点。保留端口、协议、策略和节点顺序。</p>
      <ul>
        {entries.map((entry) => (
          <li key={entry.id}>
            {entry.replacementId ? <CheckCircle size={20} /> : <WarningCircle className="unmatched" size={20} />}
            <div>
              <strong>{entry.name || "未知节点"}</strong>
              <p>{entry.provider || "未知订阅"} · {entry.reason || "找到唯一同名节点"}</p>
            </div>
          </li>
        ))}
      </ul>
      {entries.length > count && (
        <p>有 {entries.length - count} 个节点无法唯一匹配，将保留原绑定。可在“修改代理”中手动选择。</p>
      )}
      {count > 0 && <p>确认后将应用新节点配置并重载代理内核，出口 IP 可能变化。</p>}
      {error && <span role="alert">{error}</span>}
      <footer>
        <button className="button ghost" disabled={busy} onClick={onClose}>{count ? "取消" : "关闭"}</button>
        {count > 0 && !error && (
          <button className="button primary" disabled={busy} onClick={repair}>
            {busy ? "正在修复…" : `确认修复 ${count} 个节点`}
          </button>
        )}
      </footer>
    </dialog>
  );
}
