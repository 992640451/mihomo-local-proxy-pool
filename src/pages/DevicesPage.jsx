import { Activity, useCallback, useEffect, useRef, useState } from 'react';
import { apiErrorMessage, apiFetch } from '../api.js';
import { ArrowClockwise, Browser, DeviceMobile, Info } from '@phosphor-icons/react';
import { BrowserAccess } from '../components/BrowserAccess.jsx';
import { poolLabel } from '../domain.js';
import { Select } from '../components/ui.jsx';

async function request(path = '', body) {
  const response = await apiFetch(`/devices${path}`, body === undefined ? {} : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  const result = await response.json();
  if (!response.ok) throw new Error(apiErrorMessage(result, '设备操作失败'));
  return result;
}

const stateLabels = { connected: '代理已接入', waiting: '等待自动接入', disconnected: '已断开', error: '需要处理', 'restore-required': '等待清理原代理', queued: '清理后自动接入' };

export function DevicesPage({ section, ports, navigate }) {
  const browser = section === 'browser';
  return <div className="page-stack devices-page">
    <header className="home-heading device-heading">
      <h1>设备接入</h1>
      <nav className="library-switch" aria-label="接入方式">
        <button aria-pressed={!browser} onClick={() => navigate('devices', { section: 'mumu' })}>
          <DeviceMobile size={18} /> MuMu
        </button>
        <button aria-pressed={browser} onClick={() => navigate('devices', { section: 'browser' })}>
          <Browser size={18} /> 浏览器
        </button>
      </nav>
    </header>
    <Activity mode={browser ? 'hidden' : 'visible'}>
      <MuMuAccess ports={ports} />
    </Activity>
    <Activity mode={browser ? 'visible' : 'hidden'}>
      <BrowserAccess ports={ports} navigate={navigate} />
    </Activity>
  </div>;
}

function MuMuAccess({ ports }) {
  const [data, setData] = useState(null), [selected, setSelected] = useState(''), [port, setPort] = useState('');
  const [error, setError] = useState(''), [loadError, setLoadError] = useState(''), [notice, setNotice] = useState(''), [busy, setBusy] = useState('');
  const [disconnectId, setDisconnectId] = useState('');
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
  const offlineBindings = data?.bindings.filter(item => (item.enabled || item.phase === 'disconnecting' || item.deviceId === selected)
    && !data.devices.some(row => row.id === item.deviceId));
  const byPort = new Map(ports.map(item => [Number(item.port), item]));
  const labelFor = item => poolLabel(byPort.get(Number(item.port)) || item);
  const lastPort = binding?.nextPort || binding?.port;
  const defaultPort = data?.pools.some(pool => pool.port === lastPort) ? lastPort : data?.pools[0]?.port;
  const selectedPort = attached ? String(binding.port) : port || String(defaultPort || '');
  const available = data?.pools.some(item => String(item.port) === selectedPort);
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
      const result = await request(`/${id}/${action}`, action === 'connect' ? { port: Number(selectedPort) } : {});
      if (action === 'disconnect' || result.pending) {
        if (id === selected) setPort('');
        return;
      }
      if (action === 'verify') setNotice(`设备出口：${result.ip} · ${result.country}。请在目标应用中确认实际访问。`);
      else {
        setNotice('代理已接入，正在从设备验证出口…');
        try {
          const verification = await request(`/${id}/verify`, {});
          setNotice(`接入成功 · 设备出口 ${verification.ip} · ${verification.country}。`);
        } catch (cause) { setNotice(`代理设置已接入；出口尚未验证：${cause.message}`); }
      }
    } catch (cause) { setError(cause.message); }
    finally { await refresh(true); setBusy(''); }
  };
  return <div className="page-stack">
    <section className="data-card device-setup">
      <header className="device-card-head">
        <div>
          <h2>MuMu 模拟器</h2>
          <p>启动 MuMu 后选择设备和代理池。也可以通过 USB 连接已授权调试的 Android 设备。</p>
        </div>
        <button className="button ghost" disabled={Boolean(busy)} onClick={() => refresh()}>
          <ArrowClockwise size={16} /> 刷新设备
        </button>
      </header>
      {data && !data.supported ? <p className="observation-error">请启用电脑端 ADB 桥接。使用 Docker Desktop 时，请按 README 配置 Windows 桥接服务，或使用电脑端便携版。</p> : <>
        {data?.recovering && <p role="status">正在恢复设备连接，将自动重试…</p>}
        {data && !data.devices.length && !data.discoveryError && !data.recovering && <p>等待模拟器启动或真机连接，设备上线后会自动识别。</p>}
        <div className="device-fields">
          <label>设备<Select ariaLabel="设备" value={selected} disabled={Boolean(busy)} onChange={value => { setSelected(value); setPort(''); setDisconnectId(''); setError(''); setNotice(''); }}>
            <option value="">选择设备</option>
            {offlineBindings?.map(item => <option key={item.deviceId} value={item.deviceId}>{item.name}（离线）</option>)}
            {data?.devices.map(item => <option key={item.id} value={item.id}>{item.name || item.model} · {item.serial}{item.state === 'unauthorized' ? '（请允许 USB 调试）' : item.state === 'offline' ? '（离线）' : ''}</option>)}
          </Select></label>
          <label>代理池<Select ariaLabel="代理池" value={selectedPort} disabled={Boolean(busy) || Boolean(attached)} onChange={setPort}>
            <option value="">选择代理池</option>
            {data?.pools.map(item => <option key={item.port} value={String(item.port)}>{labelFor(item)}</option>)}
            {selectedPort && !available && <option value={selectedPort} disabled>{labelFor({ port: selectedPort })}（不可用）</option>}
          </Select></label>
        </div>
        {data && !data.pools.length && <p className="observation-note">请在「我的代理」中启用 HTTP 或 Mixed 代理。MuMu 暂不支持会话轮换。</p>}
        {device && !device.stable && device.state === 'device' && <p className="observation-note">此设备标识不稳定，重启后可能需要重新选择接入。</p>}
        <div className="device-actions">
          {attached ? <>
            <button className="button primary" disabled={Boolean(busy) || device?.state !== 'device' || binding.state !== 'connected'} onClick={() => act('verify', selected, 'verify')}>{busy === 'verify' ? '正在验证…' : '验证设备出口'}</button>
            <button className="button ghost" disabled={Boolean(busy)} onClick={() => act('disconnect', selected, 'disconnect')}>{busy === 'disconnect' ? '正在恢复…' : '断开并恢复原设置'}</button>
          </> : <>
            <button className="button primary" disabled={Boolean(busy) || (!cleaning && device?.state !== 'device') || !available || selectedPort === String(binding?.nextPort)} onClick={() => act('connect', selected, 'connect')}>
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
        <div>
          <strong>轻量模式 · HTTP / HTTPS 系统代理</strong>
          <p>仅覆盖遵循 Android 系统代理的应用。部分游戏、原生网络库、UDP 和 DNS 可能绕过代理，断线后可能直连。</p>
          <p>出口验证会通过明文 HTTP 查询 ipwho.is，仅用于诊断。</p>
        </div>
      </div>
    </section>
    {Boolean(data?.bindings.length) && <section className="data-card device-setup"><h2>已配置设备</h2><div className="device-bindings">
      {data.bindings.map(item => <article key={item.deviceId}>
        <div>
          <strong>{item.name} · {stateLabels[item.state] || item.state}</strong>
          <p>{labelFor(item)}{item.nextPort && ` → ${labelFor({ port: item.nextPort })}`}</p>
          {item.error && item.deviceId !== selected && <p className="observation-error" role="alert">{item.error}</p>}
        </div>
        {(item.enabled || item.nextPort || (item.phase === 'disconnecting' && item.error)) && <button className="button ghost" disabled={Boolean(busy)} onClick={() => act('disconnect', item.deviceId, 'disconnect')}>{item.nextPort ? '取消接入' : item.enabled ? '断开并恢复' : '重试清理'}</button>}
      </article>)}
    </div></section>}
  </div>;
}
