import { useNow } from "../Clock.jsx";

function formatCheckAge(checkedAt, now) {
  const timestamp = new Date(checkedAt).getTime();
  if (!Number.isFinite(timestamp)) return "已检测";
  const elapsedSeconds = Math.max(0, Math.floor((now - timestamp) / 1000));
  if (elapsedSeconds < 60) return "刚刚检测";
  if (elapsedSeconds < 3600) return `${Math.floor(elapsedSeconds / 60)} 分钟前`;
  return `${new Date(timestamp).toLocaleTimeString("zh-CN", { hour: "2-digit", minute: "2-digit", hour12: false })} 检测`;
}

export function ListenerCheck({ port, testing }) {
  const now = useNow();
  const check = port.listenerCheck;
  if (testing)
    return (
      <span className="connection busy" role="status">
        {testing}
      </span>
    );
  if (!port.enabled) return <span className="connection">已停用</span>;
  if (port.strategy === "session-round-robin" && !port.proxySession)
    return <span className="connection">等待开始</span>;
  const labels = { online: "连接正常", partial: "连接不稳", offline: "连接失败", error: "测试异常" };
  return (
    <div className="check-info" role="status">
      <span className={`connection ${check?.state || ""}`}>{labels[check?.state] || "待测试"}</span>
      {check && (
        <small title={formatCheckAge(check.checkedAt, now)}>
          {[check.country, check.latencyMs != null && check.latencyMs + " ms"].filter(Boolean).join(" · ") ||
            formatCheckAge(check.checkedAt, now)}
        </small>
      )}
    </div>
  );
}
