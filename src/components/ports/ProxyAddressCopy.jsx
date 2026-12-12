import { useEffect, useRef, useState } from "react";
import { Check, GlobeSimple, Network } from "@phosphor-icons/react";
import { proxyAddressesForPort } from "../../domain.js";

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

  useEffect(
    () => () => window.clearTimeout(copiedTimerRef.current),
    [],
  );

  const copy = async (address) => {
    try {
      await writeClipboardText(address.url);
      setCopiedProtocol(address.protocol);
      window.clearTimeout(copiedTimerRef.current);
      copiedTimerRef.current = window.setTimeout(
        () => setCopiedProtocol(null),
        1500,
      );
      const listenerWarning = ["offline", "error"].includes(
        port.listenerCheck?.state,
      );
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
    <div className="proxy-address-copy">
      <strong className="mono">{port.port}</strong>
      <span className="proxy-copy-actions">
        {addresses.map((address) => {
          const copied = copiedProtocol === address.protocol;
          const AddressIcon = copied
            ? Check
            : address.protocol === "HTTP"
              ? GlobeSimple
              : Network;
          const buttonLabel = disabled
            ? `端口 ${port.port} 已停用，无法复制 ${address.protocol} 代理地址`
            : `复制 ${address.protocol} 代理地址 ${address.url}`;
          return (
            <button
              type="button"
              key={address.protocol}
              className={`proxy-copy-button ${address.protocol.toLowerCase()}${copied ? " copied" : ""}`}
              data-copy-protocol={address.protocol}
              disabled={disabled}
              title={buttonLabel}
              aria-label={buttonLabel}
              onClick={() => copy(address)}
            >
              <AddressIcon size={16} weight={copied ? "bold" : "regular"} />
            </button>
          );
        })}
      </span>
    </div>
  );
}
