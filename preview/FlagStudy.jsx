import React, { useState } from "react";
import { ProxyMark } from "../src/components/ports/ProxyMark.jsx";
import { proxyMark } from "../src/domain.js";

const flags = import.meta.glob("../src/assets/flags/*.svg", { eager: true, import: "default", query: "?no-inline" });
const styles = [
  ["A 圆旗", "旧版 · 将现有旗帜居中裁成圆形。"],
  ["专绘圆旗", "正式版 · 按圆形重新安排图案，给星月和星区留出空间。"],
  ["完整旗面", "保留完整的 4∶3 图案，放到圆形白底上。"],
];

export function StudyMark({ row, variant }) {
  if (variant === 1) return <ProxyMark port={row} />;
  const { code, region, tone, suffix } = proxyMark(row);
  const src = flags["../src/assets/flags/" + code.toLowerCase() + ".svg"];
  return <span className="region-mark study-mark" data-tone={tone} role="img" aria-label={region+" · "+row.port}>
    {variant === 0 ? <img src={src} alt="" style={{objectFit:"cover"}}/> :
      <svg viewBox="0 0 100 100" aria-hidden="true">
        <rect width="100" height="100" fill="white" />
        <image href={src} x="11" y="21" width="78" height="58.5" />
        <rect x="11" y="21" width="78" height="58.5" fill="none" stroke="#12213c28" strokeWidth="1.5" />
      </svg>}
    <span className="port-suffix">{suffix}</span>
  </span>;
}

export function FlagStudy({ rows, variant, onChange }) {
  const [zoom, setZoom] = useState(false);
  return <section className="demo-card study">
    <header><h2>圆旗对比</h2>
      <button onClick={() => setZoom(!zoom)} aria-pressed={zoom}>{zoom ? "恢复原尺寸" : "放大查看"}</button>
    </header>
    <div className={"study-grid" + (zoom ? " zoom" : "")}>
      {styles.map(([name], index) => <button key={name} className="study-column"
        aria-pressed={variant === index} onClick={() => onChange(index)}>
        <strong>{name}</strong>
        {rows.filter(r => r.port !== 17902).map(row => <StudyMark key={row.port} row={row} variant={index}/>)}
      </button>)}
    </div>
    <footer><span role="status">{styles[variant][1]}</span><small>点击任意一列，在下方代理列表中查看</small></footer>
  </section>;
}
