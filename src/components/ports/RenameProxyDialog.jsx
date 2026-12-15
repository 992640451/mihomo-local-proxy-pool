import { useEffect, useRef, useState } from "react";
import { proxyName } from "../../domain.js";

export function RenameProxyDialog({ port, saveAlias, onClose }) {
  const dialog = useRef(null);
  const [name, setName] = useState(port.alias || "");
  const [error, setError] = useState("");
  useEffect(() => {
    const modal = dialog.current;
    modal.showModal();
    modal.querySelector("input").select();
    return () => modal.close();
  }, []);

  function submit(event) {
    event.preventDefault();
    if (saveAlias(port.port, name)) onClose();
    else setError("无法保存名称，请检查浏览器的本地存储权限。");
  }

  return (
    <dialog ref={dialog} className="proxy-dialog" aria-labelledby="rename-title" onCancel={onClose}>
      <form onSubmit={submit}>
        <h2 id="rename-title">重命名代理</h2>
        <label className="field">
          代理名称 · 127.0.0.1:{port.port}
          <input value={name} maxLength={36} placeholder={proxyName({ ...port, alias: "" })}
            onChange={(event) => setName(event.target.value)} />
        </label>
        <p>名称仅保存在此浏览器，同步显示在设备接入的代理池中。留空可恢复默认名称。</p>
        {error && <span role="alert">{error}</span>}
        <div className="dialog-actions">
          <button className="button ghost" type="button" onClick={onClose}>取消</button>
          <button className="button primary">保存名称</button>
        </div>
      </form>
    </dialog>
  );
}
