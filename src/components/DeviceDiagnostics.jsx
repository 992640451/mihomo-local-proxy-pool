import { useState } from 'react';
import { ArrowsLeftRight, Pulse } from '@phosphor-icons/react';
import './DeviceDiagnostics.css';

const names = new Intl.DisplayNames(['zh-CN'], { type: 'region' });
const country = code => code ? `${names.of(code) || code} · ${code}` : '未取得结果';
const time = value => new Date(value).toLocaleTimeString('zh-CN', { hour12: false });

function Metrics({ items }) {
  return <dl className="path-metrics">
    {items.map(([name, value]) => <div key={name}><dt>{name}</dt><dd>{value}</dd></div>)}
  </dl>;
}

function Comparison({ result }) {
  const app = result.app;
  const different = result.comparison === 'different' || app?.status === 'different';
  const same = result.comparison === 'same' && (!app || app.status === 'same');
  const vpn = { yes: '经过 VPN', no: '未经过 VPN', unknown: '未确认' };
  return <div className="path-result">
    <div className="path-heading">
      <strong className={different ? 'device-copy warning' : ''}>
        {different ? '检测到不同出口' : same ? '本次未检出差异' : '检测结果不完整'}
      </strong>
      <time dateTime={result.checkedAt}>{time(result.checkedAt)}</time>
    </div>
    <Metrics items={[[`代理通道 · ${result.port}`, country(result.proxied)], ['普通连接 · Android shell', country(result.ordinary)]]} />
    <p>{result.comparison === 'different' ? '普通连接与代理通道的公网 IP 不同。'
      : result.comparison === 'same' ? '两次请求的公网 IP 相同，无法单凭此结果确认整机覆盖。'
      : '未取得两条通道的有效结果。'}</p>
    {app && <>
      <Metrics items={[
        ['独立应用 · 默认 HTTPS', country(app.https)],
        ['独立应用 · 普通 TCP + TLS', country(app.socket)],
        ['独立应用 · 默认网络', vpn[app.vpn] || '未确认'],
      ]} />
      <p>{app.status === 'different' ? '同一测试应用访问同一站点时，默认 HTTPS 和普通 TCP 连接返回了不同地区。'
        : app.status === 'same' ? '独立应用两次查询的地区相同，仍可能使用不同的公网 IP。'
        : '独立应用检测未完成，无法确认应用出口。'}</p>
    </>}
  </div>;
}

function LabResult({ result }) {
  const { summary: s, cleanup } = result;
  return <div className="path-result">
    <div className="path-heading">
      <strong className={result.passed ? 'device-success' : 'device-copy warning'}>
        {result.passed ? 'P1 自检通过' : 'P1 检查未全部通过'}
      </strong>
      <time dateTime={result.checkedAt}>{time(result.checkedAt)}</time>
    </div>
    <Metrics items={[
      ['本地协议测试', `${s.passed} / ${s.rounds} 轮`], ['诊断通道恢复', `${s.recovered} / ${s.faults} 次`],
      ['模拟器 HTTPS', `${result.deviceHttps === 'not tested' ? '未检测' : result.deviceHttps} ${result.deviceCountries.join(' ')}`],
      ['电脑 HTTPS', `${s.egressOk}/${s.egress} ${s.countries.join(' ')}`]
    ]}/>
    <p>耗时 {(result.durationMs / 1000).toFixed(1)} 秒。双栈 TCP、UDP 和 DNS 使用本地应答，HTTPS 通过指定代理单独检测。</p>
    {Object.values(cleanup).includes(false) && <p role="alert">未能确认已恢复原始状态，请检查模拟器 VPN 和 ADB 映射。</p>}
  </div>;
}

export function DeviceDiagnostics({ device, port, busy, setBusy, request }) {
  const [results, setResults] = useState({});
  const [error, setError] = useState('');
  const emulator = /^127\.0\.0\.1:\d{4,5}$/.test(device.serial);
  const run = async mode => {
    setBusy(mode);
    setError('');
    setResults(previous => mode === 'lab' ? {} : { ...previous, compare: null });
    try {
      const result = await request(`/${device.id}/diagnose`, { port, mode });
      setResults(previous => ({ ...previous, [mode]: result, ...(result.paths && { compare: result.paths }) }));
    } catch (cause) { setError(cause.message); }
    finally { setBusy(''); }
  };
  return <section className="data-card device-setup path-panel" aria-label="网络诊断">
    <header className="device-card-head">
      <div><h2>网络诊断</h2><p>{device.name || device.model} · 端口 {port}</p></div>
      <div className="device-actions">
        <button className="button ghost" disabled={Boolean(busy)} onClick={() => run('compare')}>
          <ArrowsLeftRight size={16}/>{busy === 'compare' ? '对照中…' : '检测直连'}
        </button>
        {emulator && <button className="button ghost" disabled={Boolean(busy)} onClick={() => run('lab')}>
          <Pulse size={16}/>{busy === 'lab' ? '自检中…' : '运行 P1 自检'}
        </button>}
      </div>
    </header>
    <div aria-live="polite">
      {busy === 'lab' && <p>请将 MuMu 中的 PPM Network Lab 保持在前台，首次使用时同意 Android 授权。正在执行 6 轮测试…</p>}
      {error && <p role="alert">{error}</p>}
      {results.compare && <Comparison result={results.compare}/>}
      {results.lab && <LabResult result={results.lab}/>}
    </div>
    <div>
      <p>检测直连会用普通连接和代理通道分别通过 HTTP 查询 ipwho.is，仅显示地区和对照结果。</p>
      {emulator && <p>安装 PPM Path Check 后还会用独立应用通过 HTTPS 查询 ipinfo.io。P1 的临时 VPN 仅覆盖 PPM Network Lab。</p>}
    </div>
  </section>;
}
