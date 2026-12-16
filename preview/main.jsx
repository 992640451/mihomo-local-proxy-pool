import React, { useEffect, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import { CaretDown, Check, LinkSimple, Code, Desktop, Moon, Sun, ArrowRight, ArrowsDownUp, CheckCircle, SlidersHorizontal, PlugsConnected } from "@phosphor-icons/react";
import { proxyMark, sortPorts, PORT_SORT_OPTIONS } from "../src/domain.js";
import { ProxyMark } from "../src/components/ports/ProxyMark.jsx";
import { FlagStudy, StudyMark } from "./FlagStudy.jsx";
import { FlagGallery } from "./FlagGallery.jsx";
import { Select } from "../src/components/Select.jsx";
import "../src/styles.css";
import "../src/workspace.css";
import "../src/choices.css";
import "./preview.css";

const flags = import.meta.glob("../src/assets/flags/*.svg", { eager: true, import: "default", query: "?no-inline" });
const methods = [
  ["url", "订阅 URL", LinkSimple, "通过服务商链接更新"],
  ["yaml", "粘贴 YAML", Code, "使用本地配置内容"],
  ["client", "第三方代理软件", Desktop, "读取本机客户端配置"],
];
const rows = [
  ["JP","日本","东京 04","订阅 A",68],["US","美国","洛杉矶 01","订阅 A",126],
  ["US","美国","美国 1-1 · 原生","第三方代理软件",152],["SG","新加坡","新加坡 2-5","第三方代理软件",83],
  ["HK","香港","香港 03","订阅 B",35],["GB","英国","伦敦 02","订阅 B",195]
].map(([code,country,name,provider,delay],i) => ({
  port:17900+i,node:{code,country,name,provider},delay,createdAt:[2,1,4,3,6,5][i],alias:country+"代理",
}));

function Choice({value,options,onChange,label,leading:Leading}) {
  const [open,setOpen] = useState(false);
  const root = useRef(null);
  const trigger = useRef(null);
  const [key,title,Symbol] = options.find(item=>item[0]===value);
  useEffect(()=>{
    if (!open) return;
    const close = e => { if (!root.current.contains(e.target)) setOpen(false); };
    document.addEventListener("pointerdown",close);
    document.addEventListener("focusin",close);
    root.current.querySelector('[aria-checked="true"]').focus({preventScroll:true});
    return ()=>{document.removeEventListener("pointerdown",close);document.removeEventListener("focusin",close);};
  },[open]);
  function handle(e){
    if(e.key==="Escape"){ setOpen(false); trigger.current.focus(); }
    if(!["ArrowDown","ArrowUp"].includes(e.key)) return;
    e.preventDefault();
    if(!open) return setOpen(true);
    const items=[...root.current.querySelectorAll('[role="menuitemradio"]')];
    items[(items.indexOf(document.activeElement)+(e.key==="ArrowDown"?1:-1)+items.length)%items.length].focus();
  }
  return <div ref={root} className="choice" onKeyDown={handle}>
    <button aria-label={label} ref={trigger} aria-haspopup="menu" aria-expanded={open} onClick={()=>setOpen(!open)}>
      {Leading?<Leading/>:Symbol&&<Symbol/>}{title}<CaretDown size={13} weight="bold"/>
    </button>
    {open&&<div role="menu" className="floating">
      {options.map(([id,text,Icon,note])=><button key={id} role="menuitemradio" aria-checked={key===id}
        onClick={()=>{onChange(id); setOpen(false);trigger.current.focus();}}>
        {Icon&&<Icon size={20}/>}<span>{text}{note&&<small>{note}</small>}</span>{key===id&&<Check weight="bold"/>}
      </button>)}
    </div>}
  </div>
}

function Switcher({options,active,change,label}) {
  return <div className="variants" role="group" aria-label={label}>{options.map((name,i)=>
    <button key={name} aria-pressed={i===active} onClick={()=>change(i)}>{name}</button>)}</div>
}

function ImportPreview(){
  const [style,setStyle]=useState(0);
  const [method,setMethod]=useState("url");
  const [more,setMore]=useState(false);
  const [ready,setReady]=useState(false);
  const [saved,setSaved]=useState(false);
  const [refresh,setRefresh]=useState("1");
  function change(id){setMethod(id);setReady(false);setSaved(false);}
  return <section className="demo-card">
    <header><h2>添加订阅</h2><Switcher label="导入样式" options={["A 分段选择","B 浮层菜单"]} active={style} change={setStyle}/></header>
    {style===0?<div className="methods">{methods.map(([id,text,Icon])=>
      <button key={id} onClick={()=>change(id)} aria-pressed={method===id}><Icon weight="duotone"/>{text}</button>)}</div>:
      <div className="input-row"><strong>导入方式</strong><Choice label="导入方式" options={methods} value={method} onChange={change}/></div>}
    {method==="client"?<div className="client"><Desktop size={22}/><span>本机客户端<small>{ready?"已读取 125 个示例节点":"检测设备上的订阅配置"}</small></span>
      <button onClick={()=>setReady(true)}>{ready?"重新获取":"获取当前订阅"}</button></div>:
      <label className="field-demo">{method==="url"?"订阅地址":"Mihomo / Clash YAML"}
        {method==="url"?<input placeholder="https://example.com/subscribe?token=…" onChange={()=>setReady(false)}/>:
        <textarea placeholder="proxies: …" onChange={()=>setReady(false)}/>}
      </label>}
    <button className="more" onClick={()=>setMore(!more)} aria-expanded={more}><SlidersHorizontal/> 更多设置 <CaretDown/></button>
    {more&&<div className="input-row"><span>自动更新频率</span><Choice label="更新频率" value={refresh} onChange={setRefresh} options={[["0","15 分钟"],["1","1 小时"],["6","6 小时"],["24","24 小时"]]}/></div>}
    <footer><small role="status">{saved?"已模拟导入，未写入管理器":ready?"示例解析成功 · 125 个节点":"仅使用示例数据"}</small>
      {method!=="client"&&<button onClick={()=>{setReady(true);setSaved(false)}}>预览解析</button>}
      <button className="go" onClick={()=>setSaved(true)} disabled={!ready}>导入订阅 <ArrowRight/></button>
    </footer>
  </section>
}

function Mark({row,style}){
  if(style===0)return <ProxyMark port={row}/>;
  const mark=proxyMark(row);
  return <span className="new-mark ticket" data-tone={mark.tone} title={mark.region+" · "+row.port}>
    <img alt={mark.region} src={flags["../src/assets/flags/"+mark.code.toLowerCase()+".svg"]}/>
    <b>{mark.suffix}</b>
  </span>
}

function Proxies({variant}){
  const [style,setStyle]=useState(0);
  const [order,setOrder]=useState("port-asc");
  return <section className="demo-card listing">
    <header><h2>我的代理</h2>{variant === undefined &&
      <Switcher label="代理图标" options={["A 圆旗","B 方旗"]} active={style} change={setStyle}/>}
    <Select ariaLabel="代理排序" icon={ArrowsDownUp} value={order} onChange={setOrder}>
      {Object.entries(PORT_SORT_OPTIONS).map(([id, label]) => <option key={id} value={id}>{label}</option>)}
    </Select></header>
    {sortPorts(rows,order).map(r=><div className="line" key={r.port}>
      {variant === undefined ? <Mark row={r} style={style}/> : <StudyMark row={r} variant={variant}/>}
      <div><strong>{r.alias}</strong><code>127.0.0.1:{r.port}</code></div>
      <div className="route">{r.node.name}<small>固定节点 · Mixed · {r.node.provider}</small></div>
      <div className="latency"><CheckCircle size={16} weight="fill"/> 连接正常<small>{r.delay} ms</small></div>
    </div>)}
  </section>
}
function App(){
  const [dark,setDark]=useState(false);
  const flagsPage = new URLSearchParams(location.search).get("flags");
  const study = flagsPage === "1";
  const [variant,setVariant]=useState(1);
  useEffect(()=>{document.documentElement.dataset.theme=dark?"dark":"light"},[dark]);
  return <div className="lab"><nav><span className="app-logo"><PlugsConnected size={23} weight="bold"/></span><strong>代理端口管理</strong><i>交互预览</i>
    <button onClick={()=>setDark(!dark)} aria-label="切换主题">{dark?<Sun/>:<Moon/>}</button></nav>
    <div className="demo-pages">
      <a href="/?flags=all" aria-current={flagsPage === "all" ? "page" : undefined}>全部圆旗</a>
      <a href="/?flags=1" aria-current={study ? "page" : undefined}>样式对比</a>
      <a href="/" aria-current={!flagsPage ? "page" : undefined}>导入与排序</a>
    </div>
    {flagsPage === "all" ? <FlagGallery/> : study ? <><FlagStudy rows={rows} variant={variant} onChange={setVariant}/><Proxies variant={variant}/></> :
      <><ImportPreview/><Proxies/></>}
    </div>
}
createRoot(document.getElementById("root")).render(<App/>);
