import { Activity, useCallback, useEffect, useRef, useState } from 'react';
import { apiErrorMessage, apiFetch } from '../api.js';
import { ArrowClockwise, Browser, DeviceMobile, Info } from '@phosphor-icons/react';
import { BrowserAccess } from '../components/BrowserAccess.jsx';
import { poolLabel } from '../domain.js';
import { Select } from '../components/ui.jsx';
import { DeviceDiagnostics } from '../components/DeviceDiagnostics.jsx';

async function request(path = '', body) {
  const response = await apiFetch(`/devices${path}`, body === undefined ? {} : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  const result = await response.json();
  if (!response.ok) throw new Error(apiErrorMessage(result, '设备操作失败'));
  return result;
}

const stateLabels = { connected: '代理已接入', waiting: '等待自动接入', disconnected: '管理器未接管', error: '需要处理', 'restore-required': '等待清理原代理', queued: '清理后自动接入' };
const tunPool = pool => pool.protocol?.toUpperCase() === 'MIXED' && pool.port >= 17900 && pool.port <= 17999;
function verificationText(result) {
  if (result.vpn === 'yes') {
    const names = new Intl.DisplayNames(['zh-CN'], { type: 'region' });
    const check = key => result[key] === 'ok' ? '通过' : '未确认';
    return `独立应用已进入 VPN · HTTPS ${names.of(result.https)} · 原生 TCP ${names.of(result.socket)}。` +
      (result.status === 'different' ? '两次出口地区不同，请检查节点策略。' : '') +
      `虚拟 DNS（IPv4 / IPv6）${check('dns')} / ${check('dns6')} · UDP / STUN ${check('stun')} · 公网 UDPv4 ${check('udp4')} · 公网 UDPv6 ${check('udp6')}`;
  }
  return `代理通道出口 ${result.ip} · ${result.country}。其他连接请用下方的出口对照检查。`;
}

export function DevicesPage({ section, ports, navigate }) {
  const browser = section === 'browser';
  return <div className="page-stack devices-page">
    <header className="home-heading device-heading">
      <h1>设备接入</h1>
      <nav className="library-switch" aria-label="接入方式">
        <button aria-pressed={!browser} onClick={() => navigate('devices', { section: 'mumu' })}>
          <DeviceMobile size={18} /> 模拟器
        </button>
        <button aria-pressed={browser} onClick={() => navigate('devices', { section: 'browser' })}>
          <Browser size={18} /> 浏览器
        </button>
      </nav>
    </header>
    <Activity mode={browser ? 'hidden' : 'visible'}>
      <AndroidAccess ports={ports} />
    </Activity>
    <Activity mode={browser ? 'visible' : 'hidden'}>
      <BrowserAccess ports={ports} navigate={navigate} />
    </Activity>
  </div>;
}

const deviceStates = {
  unauthorized: '请允许 USB 调试', offline: '离线', waiting: '等待 ADB',
  adbDisabled: '请在设置 → 高级开启 Android 调试桥', unverified: '未核验本机端口', ambiguous: '实例标识或端口冲突',
};

function AndroidAccess({ ports }) {
  const [data, setData] = useState(null), [selected, setSelected] = useState(''), [port, setPort] = useState('');
  const [error, setError] = useState(''), [loadError, setLoadError] = useState(''), [notice, setNotice] = useState(''), [busy, setBusy] = useState('');
  const [disconnectId, setDisconnectId] = useState('');
  const [mode, setMode] = useState('light');
  const live = useRef(false), refreshing = useRef(null);
  const refresh = useCallback(async (force = false) => {
    if (refreshing.current && !force) return;
    const pending = request();
    refreshing.current = pending;
    try {
      const result = await pending;
      if (![result?.devices, result?.pools, result?.bindings].every(Array.isArray)) {
        throw new Error("设备信息不完整，请刷新设备后重试。");
      }
      if (live.current && refreshing.current === pending) { setData(result); setLoadError(''); }
    } catch (cause) { if (live.current && refreshing.current === pending) setLoadError(cause.message); }
    finally { if (refreshing.current === pending) refreshing.current = null; }
  }, []);
  useEffect(() => {
    live.current = true;
    refresh();
    const timer = setInterval(refresh, 5000);
    return () => { live.current = false; clearInterval(timer); };
  }, [refresh]);
  useEffect(() => {
    if (!data) return;
    setSelected(current => {
      if (data.devices.some(item => item.id === current) || data.bindings.some(item => item.deviceId === current)) return current;
      return data.devices.find(item => item.state === 'device')?.id
        || data.bindings.find(item => item.phase === 'disconnecting' || item.enabled)?.deviceId || '';
    });
  }, [data]);
  const device = data?.devices.find(item => item.id === selected);
  const binding = data?.bindings.find(item => item.deviceId === selected);
  const cleaning = binding?.phase === 'disconnecting';
  const queued = Boolean(binding?.nextPort);
  const attached = binding?.enabled && !cleaning;
  const tun = (attached || cleaning ? binding.mode : mode) === 'tun';
  const pools = data?.pools.filter(pool => !tun || tunPool(pool)) || [];
  const canTunnel = device?.canTunnel;
  const offlineBindings = data?.bindings.filter(item => (item.enabled || item.phase === 'disconnecting' || item.deviceId === selected)
    && !data.devices.some(row => row.id === item.deviceId));
  const byPort = new Map(ports.map(item => [Number(item.port), item]));
  const labelFor = item => poolLabel(byPort.get(Number(item.port)) || item);
  const lastPort = binding?.nextPort || binding?.port;
  const defaultPort = pools.some(pool => pool.port === lastPort) ? lastPort : pools[0]?.port;
  const selectedPort = attached ? String(binding.port) : port || String(defaultPort || '');
  const available = pools.some(item => String(item.port) === selectedPort);
  const disconnecting = data?.bindings.find(item => item.deviceId === disconnectId);
  // A failed disconnect can also appear in the polling result and the binding.
  const alert = loadError || data?.discoveryError || binding?.error || error;
  useEffect(() => {
    if (binding?.state === 'waiting' || cleaning) setNotice('');
  }, [binding?.state, cleaning]);
  useEffect(() => {
    if (disconnecting?.state !== 'disconnected' || disconnecting.enabled) return;
    setError('');
    setNotice(`${disconnecting.name} 已断开。已检查系统代理和 ADB 通道，原有或手动修改的代理设置会保留。`);
    setDisconnectId('');
  }, [disconnecting]);
  const act = async (name, id, action) => {
    setBusy(name); setError(''); setNotice('');
    setDisconnectId(action === 'disconnect' ? id : '');
    try {
      const result = await request(`/${id}/${action}`, action === 'connect' ? { port: Number(selectedPort), mode: tun ? 'tun' : 'light' } : {});
      if (action === 'disconnect' || result.pending) {
        if (id === selected) setPort('');
        return;
      }
      if (action === 'verify') setNotice(verificationText(result));
      else {
        const installed = result.companion?.installed;
        const summary = installed?.length ? `已安装或更新 ${installed.join('、')}。` : '';
        if (result.companion?.warning) {
          setNotice(`${summary}整机代理已接入，已跳过出口验证。${result.companion.warning}`);
          return;
        }
        setNotice(`${summary}代理已接入，正在从设备验证出口…`);
        try {
          const verification = await request(`/${id}/verify`, {});
          setNotice(summary + verificationText(verification));
        } catch (cause) { setNotice(`${summary}代理已接入，出口尚未验证。${cause.message}`); }
      }
    } catch (cause) { setError(cause.message); }
    finally { await refresh(true); setBusy(''); }
  };
  return <div className="page-stack">
    <section className="data-card device-setup">
      <header className="device-card-head">
        <div>
          <h2>模拟器与 Android 设备</h2>
          <p>Windows 支持 MuMu、Genymotion Desktop 和 BlueStacks 5。真机请通过 USB 连接并允许调试。</p>
        </div>
        <button className="button ghost" disabled={Boolean(busy)} onClick={() => refresh()}>
          <ArrowClockwise size={16} /> 刷新设备
        </button>
      </header>
      {data && !data.supported ? <p className="observation-error">请启用电脑端 ADB 桥接。使用 Docker Desktop 时，请按 README 配置 Windows 桥接服务，或使用电脑端便携版。</p> : <>
        {data?.recovering && <p role="status">正在恢复设备连接，将自动重试…</p>}
        {data && !data.devices.length && !data.discoveryError && !data.recovering && <p>等待模拟器启动或真机连接，设备上线后会自动识别。</p>}
        <div className="device-fields mumu-fields">
          <label>设备<Select ariaLabel="设备" value={selected} disabled={Boolean(busy)} onChange={value => { setSelected(value); setMode('light'); setPort(''); setDisconnectId(''); setError(''); setNotice(''); }}>
            <option value="">选择设备</option>
            {offlineBindings?.map(item => <option key={item.deviceId} value={item.deviceId}>{item.name}（离线）</option>)}
            {data?.devices.map(item => <option key={item.id} value={item.id}>{[item.provider, item.name || item.model, item.serial, deviceStates[item.state]].filter(Boolean).join(' · ')}</option>)}
          </Select></label>
          <label>代理模式<Select ariaLabel="代理模式" value={tun ? 'tun' : 'light'} disabled={Boolean(busy || attached || cleaning)} onChange={value => { setMode(value); setPort(''); setError(''); setNotice(''); }}>
            <option value="light">轻量 · 系统代理</option>
            <option disabled={!canTunnel} value="tun">整机 · TUN</option>
          </Select></label>
          <label>代理池<Select ariaLabel="代理池" value={selectedPort} disabled={Boolean(busy) || Boolean(attached)} onChange={setPort}>
            <option value="">选择代理池</option>
            {pools.map(item => <option key={item.port} value={String(item.port)}>{labelFor(item)}</option>)}
            {selectedPort && !available && <option value={selectedPort} disabled>{labelFor({ port: selectedPort })}（不可用）</option>}
          </Select></label>
        </div>
        {data && !pools.length && <p className="observation-note">请在「我的代理」中启用{tun ? ' Mixed（17900–17999）' : ' HTTP 或 Mixed '}代理。模拟器暂不支持会话轮换。</p>}
        {attached && <p className="observation-note">切换模式或代理池前，请先断开并恢复原设置。</p>}
        {tun && busy === 'connect' && !notice && <p role="status">正在检查配套应用并建立整机通道。请留意模拟器的应用安装和 VPN 授权提示。</p>}
        {device?.state === 'device' && !canTunnel && <p className="observation-note">当前设备仅支持轻量代理。整机模式需要 Windows 主机核验模拟器归属，且 Android 版本至少为 10。</p>}
        {device && !device.stable && device.state === 'device' && <p className="observation-note">此设备标识不稳定，重启后可能需要重新选择接入。</p>}
        <div className="device-actions">
          {attached ? <>
            <button className="button primary" disabled={Boolean(busy) || device?.state !== 'device' || binding.state !== 'connected'} onClick={() => act('verify', selected, 'verify')}>{busy === 'verify' ? '正在验证…' : tun ? '验证整机出口' : '验证代理出口'}</button>
            <button className="button ghost" disabled={Boolean(busy)} onClick={() => act('disconnect', selected, 'disconnect')}>{busy === 'disconnect' ? '正在恢复…' : '断开并恢复原设置'}</button>
          </> : <>
            <button className="button primary" disabled={Boolean(busy) || (tun && (cleaning || !canTunnel)) || (!cleaning && device?.state !== 'device') || !available || selectedPort === String(binding?.nextPort)} onClick={() => act('connect', selected, 'connect')}>
              {busy === 'connect' ? '正在处理…' : queued ? '更换接入代理池' : cleaning ? '清理后接入' : '一键接入'}
            </button>
            {queued && <button className="button ghost" disabled={Boolean(busy)} onClick={() => act('disconnect', selected, 'disconnect')}>取消接入</button>}
          </>}
          <span className="muted">{binding ? stateLabels[binding.state] || '正在检查' : '接入后自动维护连接'}</span>
        </div>
        {cleaning && <p className="observation-note" role="status">
          {queued ? `已安排接入 ${labelFor({ port: binding.nextPort })}。将先清理原代理，再自动接入。` : '已停止自动接入。设备恢复连接后会自动清理原代理。'}
          清理完成前，设备可能仍在使用原代理。
        </p>}
      </>}
      {alert && <p className="observation-error" role="alert">{alert}</p>}
      {notice && <p role="status">{notice}</p>}
      <div className="device-note">
        <Info size={18} />
        {tun ? <div>
          <strong>整机模式 · Android VPN</strong>
          <p>点击「一键接入」会通过 ADB 自动补装 PPM Network Lab 和出口验证工具 PPM Path Check，必要时升级旧版主应用。首次连接请在模拟器中允许 VPN。</p>
          <p>接入后暂停系统 HTTP 代理，接管普通应用的 IPv4、IPv6、TCP、UDP 和 DNS。UDP 和 IPv6 需要节点支持。</p>
          <p>电脑通道中断时，运行中的 VPN 会阻断联网。关闭 VPN、强停应用或重启期间可能直连。验证使用 PPM Path Check 访问 ipinfo.io、Cloudflare STUN 和公共 DNS。</p>
        </div> : <div>
          <strong>轻量模式 · HTTP / HTTPS 系统代理</strong>
          <p>仅覆盖遵循 Android 系统代理的应用。部分游戏、原生网络库、UDP 和 DNS 可能绕过代理，断线后可能直连。</p>
          <p>出口验证会通过明文 HTTP 查询 ipwho.is，仅用于诊断。</p>
        </div>}
      </div>
    </section>
    {!tun && data?.supported && device?.state === 'device' && available && !cleaning &&
      <DeviceDiagnostics key={`${selected}:${selectedPort}:${Boolean(attached)}`}
        device={device} port={Number(selectedPort)} busy={busy} setBusy={setBusy} request={request} />}
    {Boolean(data?.bindings.length) && <section className="data-card device-setup"><h2>已配置设备</h2><div className="device-bindings">
      {data.bindings.map(item => <article key={item.deviceId}>
        <div>
          <strong>{item.name} · {stateLabels[item.state] || item.state}</strong>
          <p>{item.mode === 'tun' ? '整机 TUN' : '轻量'} · {labelFor(item)}{item.nextPort && ` → ${labelFor({ port: item.nextPort })}`}</p>
          {item.error && item.deviceId !== selected && <p className="observation-error" role="alert">{item.error}</p>}
        </div>
        {(item.enabled || item.nextPort || (item.phase === 'disconnecting' && item.error)) && <button className="button ghost" disabled={Boolean(busy)} onClick={() => act('disconnect', item.deviceId, 'disconnect')}>{item.nextPort ? '取消接入' : item.enabled ? '断开并恢复' : '重试清理'}</button>}
      </article>)}
    </div></section>}
  </div>;
}
