import { useNow } from "../Clock.jsx";

function formatCheckAge(checkedAt, now) {
  const timestamp = new Date(checkedAt).getTime();
  if (!Number.isFinite(timestamp)) return "已检测";
  const elapsedSeconds = Math.max(
    0,
    Math.floor((now - timestamp) / 1000),
  );
  if (elapsedSeconds < 60) return "刚刚检测";
  if (elapsedSeconds < 3600) return `${Math.floor(elapsedSeconds / 60)} 分钟前`;
  return `${new Date(timestamp).toLocaleTimeString("zh-CN", { hour: "2-digit", minute: "2-digit", hour12: false })} 检测`;
}

export function ListenerCheck({ port, testing = false }) {
  const now = useNow();
  const check = port.listenerCheck;
  const isGlobal = port.isGlobal;
  let state = check?.state || "idle";
  let label = isGlobal ? "待检测" : "未检测";
  let meta = port.enabled === false ? "配置已停用" : "点击右侧检测";

  if (testing) {
    state = "checking";
    label = "检测中";
    meta = isGlobal ? "正在检测出口" : "正在检查端口";
  } else if (state === "online") {
    label = isGlobal ? "出口正常" : "可连接";
    meta = formatCheckAge(check.checkedAt, now);
  } else if (state === "offline") {
    label = "连接失败";
    meta = formatCheckAge(check.checkedAt, now);
  } else if (state === "error") {
    label = "检测异常";
    meta = formatCheckAge(check.checkedAt, now);
  } else if (/已写入|已重载/.test(port.lastChecked || "")) {
    meta = "配置已更新";
  }

  const hasLatency =
    check?.latencyMs !== null &&
    check?.latencyMs !== undefined &&
    Number.isFinite(Number(check.latencyMs));
  const latency = hasLatency ? Number(check.latencyMs) : null;
  const accessibleText = `${label}${latency === null ? "" : `，延迟 ${latency} 毫秒`}，${meta}`;
  return (
    <div
      className={`listener-check ${state}`}
      title={accessibleText}
      aria-label={accessibleText}
    >
      <div className="listener-check-main">
        <span className="listener-check-status">
          <i aria-hidden="true" />
          {label}
        </span>
        {latency !== null && (
          <span className="listener-check-latency">{latency} ms</span>
        )}
      </div>
      <small>{meta}</small>
    </div>
  );
}
