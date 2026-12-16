import { Icon } from "../ui.jsx";
import { RegionFlag } from "../RegionFlag.jsx";

export function PoolVerificationDialog({ verification, onClose }) {
  if (!verification) return null;
  const { port, result } = verification;
  return (
    <div
      className="modal-backdrop"
      onMouseDown={(event) => event.target === event.currentTarget && onClose()}
    >
      <section
        className="verification-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby="verification-title"
      >
        <header>
          <div>
            <span className="eyebrow">POOL VERIFICATION</span>
            <h2 id="verification-title">端口 {port} 验证结果</h2>
          </div>
          <button className="icon-button" onClick={onClose} aria-label="关闭">
            <Icon name="close" />
          </button>
        </header>
        <div className="verification-metrics">
          <div>
            <strong>
              {result.successes}/{result.attempts}
            </strong>
            <span>成功连接</span>
          </div>
          <div>
            <strong>{result.uniqueExitCount}</strong>
            <span>唯一出口</span>
          </div>
          <div>
            <strong>{result.failures}</strong>
            <span>失败连接</span>
          </div>
        </div>
        <div className="verification-list">
          {result.distribution.map((exit) => (
            <div className="verification-exit" key={exit.ip}>
              <span className="flag"><RegionFlag code={exit.countryCode} /></span>
              <div>
                <strong>{exit.ip}</strong>
                <small>
                  {exit.country}
                  {exit.region ? ` · ${exit.region}` : ""}
                </small>
              </div>
              <b>{exit.count} 次</b>
              <span>{exit.averageLatencyMs} ms</span>
            </div>
          ))}
          {!result.distribution.length && (
            <div className="pool-empty">没有检测到可用出口</div>
          )}
        </div>
        {result.failures > 0 && (
          <p className="verification-note">
            有 {result.failures} 次连接失败。可在节点列表中检查延迟或切换节点。
          </p>
        )}
        <footer>
          <button className="button primary" onClick={onClose}>
            完成
          </button>
        </footer>
      </section>
    </div>
  );
}
