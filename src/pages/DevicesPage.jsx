import { useCallback, useEffect, useRef, useState } from 'react';
import { apiErrorMessage, apiFetch } from '../api.js';
import { PageHead } from '../components/ui.jsx';

async function request(path = '', body) {
  const response = await apiFetch(`/devices${path}`, body === undefined ? {} : { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  const result = await response.json();
  if (!response.ok) throw new Error(apiErrorMessage(result, '设备操作失败'));
  return result;
}

const stateLabels = { connected: '代理已接入', waiting: '等待设备连接', disconnected: '已断开', error: '需要处理', 'restore-required': '等待恢复原设置' };

export function DevicesPage() {
  const [data, setData] = useState(null), [selected, setSelected] = useState(''), [port, setPort] = useState('');
  const [error, setError] = useState(''), [loadError, setLoadError] = useState(''), [notice, setNotice] = useState(''), [busy, setBusy] = useState('');
  const live = useRef(false), refreshing = useRef(false);
  const refresh = useCallback(async () => {
    if (refreshing.current) return;
    refreshing.current = true;
    try {
      const result = await request();
      if (![result?.devices, result?.pools, result?.bindings].every(Array.isArray)) {
        throw new Error("设备信息不完整，请刷新设备后重试。");
      }
      if (live.current) { setData(result); setLoadError(''); }
    } catch (cause) { if (live.current) setLoadError(cause.message); }
    finally { refreshing.current = false; }
  }, []);
  useEffect(() => {
    live.current = true;
    refresh();
    const timer = setInterval(refresh, 5000);
    return () => { live.current = false; clearInterval(timer); };
  }, [refresh]);
  useEffect(() => {
    if (!data) return;
    setSelected(current => current || data.devices.find(item => item.state === 'device')?.id || '');
    setPort(current => current || String(data.pools[0]?.port || ''));
  }, [data]);
  const device = data?.devices.find(item => item.id === selected);
  const binding = data?.bindings.find(item => item.deviceId === selected);
  const attached = binding && (binding.enabled || binding.phase !== 'disconnected');
  const act = async (name, id, action) => {
    setBusy(name); setError(''); setNotice('');
    try {
      const result = await request(`/${id}/${action}`, action === 'connect' ? { port: Number(port) } : {});
      if (action === 'disconnect') setNotice(result.pending ? '已停止自动接入，设备上线后将恢复原设置。' : '已断开，并保留或恢复设备原有的代理设置。');
      else if (action === 'verify') setNotice(`设备出口：${result.ip} · ${result.country}。请在目标应用中确认实际访问。`);
      else {
        setNotice('代理已接入，正在从设备验证出口…');
        try {
          const verification = await request(`/${id}/verify`, {});
          setNotice(`接入成功 · 设备出口 ${verification.ip} · ${verification.country}。`);
        } catch (cause) { setNotice(`代理设置已接入；出口尚未验证：${cause.message}`); }
      }
    } catch (cause) { setError(cause.message); }
    finally { await refresh(); setBusy(''); }
  };
  return <div className="page-stack devices-page">
    <PageHead eyebrow="DEVICES" title="设备接入" description="让 MuMu 使用电脑上的代理池。免安装 APK，无需 root，也不用填写电脑 IP。" action={<button className="button ghost" disabled={Boolean(busy)} onClick={refresh}>刷新设备</button>} />
    <section className="data-card device-scope">
      <strong>轻量模式 · HTTP / HTTPS 系统代理</strong>
      <p>适用于浏览器及遵循 Android 系统代理的应用。部分游戏、原生网络库、UDP 和 DNS 查询可能绕过代理；此模式不保证全设备流量接管，也不提供断线防直连。</p>
    </section>
    {(error || loadError) && <p className="observation-error" role="alert">{error || loadError}</p>}
    {notice && <p className="observation-note" role="status">{notice}</p>}
    {data && !data.supported ? <section className="data-card device-setup"><h2>请启用电脑端 ADB 桥接</h2><p>使用 Docker Desktop 时，请按 README 的设备接入说明配置 Windows 桥接服务。也可以使用电脑端便携版。</p></section> : <section className="data-card device-setup">
      <div><h2>一键接入</h2><p className="muted">先启动 MuMu；只有一个设备和端口池时，会自动选好。</p></div>
      {data?.discoveryError && <p className="observation-error">{data.discoveryError}</p>}
      {data && !data.devices.length && !data.discoveryError && <p className="empty-state">暂无设备。启动 MuMu 后点击“刷新设备”；真机请连接 USB 并允许调试。</p>}
      <div className="device-fields">
        <label>设备<select value={selected} disabled={Boolean(busy)} onChange={event => { setSelected(event.target.value); setError(''); setNotice(''); }}>
          <option value="">选择设备</option>
          {data?.devices.map(item => <option key={item.id} value={item.id}>{item.name || item.model} · {item.serial}{item.state === 'unauthorized' ? '（请允许 USB 调试）' : item.state === 'offline' ? '（离线）' : ''}</option>)}
        </select></label>
        <label>代理池<select value={attached ? String(binding.port) : port} disabled={Boolean(busy) || Boolean(attached)} onChange={event => setPort(event.target.value)}>
          <option value="">选择代理池</option>
          {data?.pools.map(item => <option key={item.port} value={String(item.port)}>{item.port} · {item.routeName}</option>)}
          {attached && !data?.pools.some(item => item.port === binding.port) && <option value={String(binding.port)}>{binding.port}（不可用）</option>}
        </select></label>
      </div>
      {data && !data.pools.length && <p className="observation-note">请先在“代理端口”中创建 HTTP 或 Mixed 端口池。轻量接入暂不支持会话轮换。</p>}
      {device && !device.stable && device.state === 'device' && <p className="observation-note">此设备标识不稳定，重启后可能需要重新选择接入。</p>}
      <div className="device-actions">
        {attached ? <>
          <button className="button primary" disabled={Boolean(busy) || device?.state !== 'device' || !binding.enabled} onClick={() => act('verify', selected, 'verify')}>{busy === 'verify' ? '正在验证…' : '验证设备出口'}</button>
          <button className="button ghost" disabled={Boolean(busy)} onClick={() => act('disconnect', selected, 'disconnect')}>{busy === 'disconnect' ? '正在恢复…' : '断开并恢复原设置'}</button>
        </> : <button className="button primary" disabled={Boolean(busy) || device?.state !== 'device' || !data?.pools.some(item => String(item.port) === port)} onClick={() => act('connect', selected, 'connect')}>{busy === 'connect' ? '正在接入并验证…' : '一键接入'}</button>}
        <span className="muted">{attached ? stateLabels[binding.state] || '正在检查' : '接入后自动维护连接'}</span>
      </div>
      {binding?.error && <p className="observation-error">{binding.error}</p>}
    </section>}
    {Boolean(data?.bindings.length) && <section className="data-card device-setup"><h2>已配置设备</h2><div className="device-bindings">
      {data.bindings.map(item => <article key={item.deviceId}>
        <div><strong>{item.name}</strong><p>端口池 {item.port} · {stateLabels[item.state] || item.state}</p>{item.error && <p className="observation-error">{item.error}</p>}</div>
        {(item.enabled || item.phase !== 'disconnected') && <button className="button ghost" disabled={Boolean(busy)} onClick={() => act('disconnect', item.deviceId, 'disconnect')}>断开并恢复</button>}
      </article>)}
    </div></section>}
    <p className="device-footnote">使用 Docker 时请保持电脑端 ADB 桥接服务运行。新设备首次需允许 ADB 调试。设备出口验证会向 ipwho.is 发起一次明文 HTTP 查询，仅用于诊断。</p>
  </div>;
}
