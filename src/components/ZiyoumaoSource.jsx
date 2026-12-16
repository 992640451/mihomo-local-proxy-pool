import { useEffect, useRef, useState } from "react";
import { apiFetch, apiErrorMessage } from "../api.js";
import { ziyoumaoDatabaseLimit } from "../../shared/ziyoumao.js";
import { Select } from "./ui.jsx";

async function request(action, data) {
  const file = data instanceof File;
  const response = await apiFetch("/ziyoumao/" + action, {
    method: "POST",
    headers: { "Content-Type": file ? "application/octet-stream" : "application/json" },
    body: file ? data : JSON.stringify(data),
  });
  const result = await response.json();
  if (!response.ok) throw new Error(apiErrorMessage(result));
  return result;
}

export function CopyZiyoumaoAddress({ id, ticket }) {
  const [status, setStatus] = useState("");
  const copy = async () => {
    setStatus("复制中…");
    try {
      const { url } = await request("copy", { id, ticket });
      await navigator.clipboard.writeText(url);
      setStatus("已复制");
    } catch (error) {
      setStatus(error instanceof DOMException || !navigator.clipboard ? "请允许浏览器访问剪贴板" : error.message);
    }
  };
  return (
    <button type="button" className="button ghost" onClick={copy} disabled={status === "复制中…"} onBlur={() => setStatus("")}>
      {status || "复制地址"}
    </button>
  );
}

export function ZiyoumaoSource({ target, settings, onSaved, cancel, children }) {
  const input = useRef(null);
  const started = useRef(false);
  const [profiles, setProfiles] = useState([]);
  const [selected, setSelected] = useState(null);
  const [preview, setPreview] = useState(null);
  const [busy, setBusy] = useState("");
  const [message, setMessage] = useState("");

  const run = async (action, operation) => {
    setBusy(action);
    setMessage("");
    try {
      await operation();
    } catch (error) {
      setMessage(error.message);
    } finally {
      setBusy("");
    }
  };
  const choose = async (profile) => {
    setSelected(profile);
    setPreview(null);
    if (!profile) return;
    setBusy("preview");
    setPreview(await request("preview", { ticket: profile.ticket }));
  };
  const detect = (file) => run("detect", async () => {
    setProfiles([]);
    setSelected(null);
    setPreview(null);
    if (file && (file.size > ziyoumaoDatabaseLimit || !file.size)) throw new Error("请选择不超过 4 MB 的有效数据库。");
    const result = await request("profiles", file || {});
    setProfiles(result.profiles);
    if (result.profiles.length === 1) await choose(result.profiles[0]);
  });
  const save = () => run("save", async () => {
    const record = target ? { id: target.id } : settings;
    await request("import", { ...record, ticket: selected.ticket });
    setProfiles([]);
    setSelected(null);
    setPreview(null);
    await onSaved();
  });
  // The card action already requests detection. Never fetch on an ordinary page visit.
  useEffect(() => {
    if (target && !started.current) {
      started.current = true;
      detect();
    }
  }, [target]);

  return (
    <div className="ziyoumao-source">
      <div className="ziyoumao-row">
        <strong>{target ? "更新「" + target.name + "」的订阅地址" : "第三方代理软件"}</strong>
        <button className="button ghost" disabled={!!busy} onClick={() => detect()}>
          {busy === "detect" ? "读取中…" : profiles.length ? "重新获取" : "获取当前订阅"}
        </button>
      </div>
      <details className="ziyoumao-file">
        <summary>其他设备或自定义路径</summary>
        <p>选择第三方代理软件的 database.sqlite 文件。Windows 通常保存在 <code>%APPDATA%\ziyoumao\ziyoumao</code>。</p>
        <p>文件将发送到当前管理服务临时解析，读取后删除。请仅在可信的管理服务上使用。</p>
        <input ref={input} type="file" hidden accept=".sqlite" aria-label="第三方代理软件数据库"
          onChange={(event) => {
            const file = event.target.files[0];
            event.target.value = "";
            if (file) detect(file);
          }} />
        <button className="button ghost" disabled={!!busy} onClick={() => input.current.click()}>选择数据库文件</button>
      </details>
      {profiles.length > 1 && (
        <fieldset disabled={!!busy}>
          <Select ariaLabel="第三方代理软件配置" value={selected?.ticket || ""}
            onChange={(key) => run("preview", () => choose(profiles.find((p) => p.ticket === key)))}>
            <option value="">请选择第三方代理软件配置</option>
            {profiles.map((p) => <option key={p.ticket} value={p.ticket}>{p.label}</option>)}
          </Select>
        </fieldset>
      )}
      {selected && (
        <div className="ziyoumao-row">
          <div>
            <strong>{selected.label}</strong>
            <div className="mono">{selected.address}</div>
          </div>
          <CopyZiyoumaoAddress key={selected.ticket} ticket={selected.ticket} />
        </div>
      )}
      {busy === "preview" && <span role="status">正在解析 Clash 节点…</span>}
      {preview && (
        <div className="subscription-preview" role="status">
          <strong>解析成功：{preview.nodeCount} 个节点</strong>
          <span>{preview.sample.map((item) => item.name).join("、")}</span>
        </div>
      )}
      {message && <div className="subscription-message" role="alert">{message}</div>}
      {target ? <p>确认后将替换原地址并刷新节点，保留订阅设置。请核对账号，避免更换到其他订阅。</p> : children}
      <div className="ziyoumao-actions">
        {target && <button className="button ghost" disabled={busy === "save"} onClick={cancel}>取消</button>}
        <button className="button primary" disabled={!!busy || !preview} onClick={save}>
          {busy === "save" ? "保存中…" : target ? "确认更新地址" : "导入订阅"}
        </button>
      </div>
    </div>
  );
}
