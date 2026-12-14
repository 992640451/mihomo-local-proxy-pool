import { useEffect, useRef, useState } from "react";
import { CaretDown, Check, Copy } from "@phosphor-icons/react";
import { proxyAddressesForPort } from "../../domain.js";
import { Menu } from "./Menu.jsx";

async function writeClipboardText(value) {
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(value);
      return;
    }
  } catch {}

  const textarea = document.createElement("textarea");
  textarea.value = value;
  textarea.setAttribute("readonly", "");
  textarea.style.position = "fixed";
  textarea.style.opacity = "0";
  document.body.appendChild(textarea);
  textarea.select();
  const copied = document.execCommand("copy");
  textarea.remove();
  if (!copied) throw new Error("clipboard unavailable");
}

export function ProxyAddressCopy({ port, onNotice }) {
  const addresses = proxyAddressesForPort(port);
  const disabled = port.enabled === false;
  const [copiedProtocol, setCopiedProtocol] = useState(null);
  const copiedTimerRef = useRef(null);

  useEffect(() => () => window.clearTimeout(copiedTimerRef.current), []);

  const copy = async (address) => {
    try {
      await writeClipboardText(address.url);
      setCopiedProtocol(address.protocol);
      window.clearTimeout(copiedTimerRef.current);
      copiedTimerRef.current = window.setTimeout(() => setCopiedProtocol(null), 1500);
      const listenerWarning = ["offline", "error"].includes(port.listenerCheck?.state);
      onNotice({
        tone: listenerWarning ? "warning" : "success",
        text: `已复制 ${address.protocol} 代理：${address.url}${listenerWarning ? "（最近一次检测不可连接）" : ""}`,
      });
    } catch {
      onNotice({
        tone: "danger",
        text: `复制失败，请手动复制：${address.url}`,
      });
    }
  };

  return (
    <div className="copy-group">
      <button
        className="action-btn"
        disabled={disabled}
        onClick={() => copy(addresses[0])}
        title={addresses[0].url}
        aria-label={`复制 ${addresses[0].protocol} 代理地址 ${addresses[0].url}`}
      >
        {copiedProtocol ? <Check size={17} /> : <Copy size={17} />}
        {copiedProtocol ? "已复制" : "复制地址"}
      </button>
      {addresses.length > 1 && !disabled && (
        <Menu label="选择复制协议" icon={<CaretDown />}>
          {addresses.map((address) => (
            <button key={address.protocol} onClick={() => copy(address)}>
              复制 {address.protocol} 地址
            </button>
          ))}
        </Menu>
      )}
    </div>
  );
}
