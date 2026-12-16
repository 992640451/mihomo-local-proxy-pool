import { RegionFlag } from "../RegionFlag.jsx";
import { proxyMark } from "../../domain.js";

export function ProxyMark({ port }) {
  const { code, region, tone, suffix } = proxyMark(port);
  const label = `${region} · 端口 ${port.port}`;

  return (
    <span className="region-mark" data-tone={tone} role="img" aria-label={label} title={label}>
      <RegionFlag code={code} />
      <span className="port-suffix" aria-hidden="true">{suffix}</span>
    </span>
  );
}
