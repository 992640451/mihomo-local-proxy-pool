import React, { useState } from "react";
import { MagnifyingGlass } from "@phosphor-icons/react";
import { ProxyMark } from "../src/components/ports/ProxyMark.jsx";
import { isoRegions, regions, regionName } from "../shared/regions.js";

const english = new Intl.DisplayNames(["en"], { type: "region" });
const entries = regions.map((code, index) => {
  const country = regionName(code);
  return {
    code,
    country,
    port: 17900 + index % 100,
    node: { code, country },
    keywords: [code, country, english.of(code), code === "GB" ? "UK" : ""].map(name => name.toLowerCase()),
  };
});

export function FlagGallery() {
  const [query, setQuery] = useState("");
  const [zoom, setZoom] = useState(false);
  const term = query.trim().toLowerCase();
  const matches = entries.filter(entry => entry.keywords.some(name => name.includes(term)));
  if (term) matches.sort((a, b) => Number(b.keywords.includes(term)) - Number(a.keywords.includes(term)));
  return (
    <section className="demo-card gallery">
      <header>
        <h2>专绘圆旗</h2>
        <button aria-pressed={zoom} onClick={() => setZoom(!zoom)}>{zoom ? "恢复原尺寸" : "放大查看"}</button>
      </header>
      <div className="gallery-controls">
        <label><MagnifyingGlass size={18}/><input type="search" aria-label="查找国家或地区"
          placeholder="输入国家、地区或代码" value={query} onChange={e => setQuery(e.target.value)} /></label>
        <span role="status">{matches.length} / {regions.length}</span>
      </div>
      <div className={"gallery-grid" + (zoom ? " enlarged" : "")}>
        {matches.map(row => <div key={row.code} className="gallery-item" data-region={row.code}>
          <ProxyMark port={row} />
          <span>{row.country} <small>{row.code}</small></span>
        </div>)}
      </div>
      {!matches.length && <p>未找到匹配项，请试试其他名称或两位代码。</p>}
      <footer><small>含 {isoRegions.length} 个标准代码与 {regions.length - isoRegions.length} 个扩展代码，端口数字为示例。</small></footer>
    </section>
  );
}
