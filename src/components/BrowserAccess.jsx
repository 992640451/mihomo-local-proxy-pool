import { useEffect, useState } from 'react';
import { ArrowRight, LockSimple, LinkSimple } from '@phosphor-icons/react';
import { apiErrorMessage, apiFetch } from '../api.js';
import { ProxyAddressCopy } from './ports/ProxyAddressCopy.jsx';
import { poolLabel } from '../domain.js';
import { Select } from './ui.jsx';

async function roxyConfig(options) {
  const response = await apiFetch('/browser/roxy/config', options);
  const payload = await response.json();
  if (!response.ok) throw new Error(apiErrorMessage(payload, '无法访问 Roxy 配置'));
  return payload;
}

function RoxyAccess({ navigate }) {
  const [config, setConfig] = useState(null);
  const [apiPort, setApiPort] = useState('');
  const [apiKey, setApiKey] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [message, setMessage] = useState('');

  useEffect(() => {
    if (config || error) return;
    const controller = new AbortController();
    roxyConfig({ signal: controller.signal }).then(result => {
      if (controller.signal.aborted) return;
      setConfig(result);
      setApiPort(result.apiPort || 50000);
    }).catch(reason => {
      if (!controller.signal.aborted) setError(reason.message);
    });
    return () => controller.abort();
  }, [config, error]);

  const connect = async event => {
    event.preventDefault();
    setBusy(true);
    setMessage('');
    setError('');
    try {
      const result = await roxyConfig({
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ apiPort: Number(apiPort), ...(apiKey ? { apiKey } : {}) }),
      });
      setConfig(result.config);
      setApiPort(result.config.apiPort);
      setApiKey('');
      setMessage(`连接成功，已读取 ${result.workspaces?.length || 0} 个团队或项目。`);
    } catch (reason) {
      setError(reason.message);
    } finally {
      setBusy(false);
    }
  };

  return <section className="data-card device-setup">
    <header className="device-card-head">
      <div>
        <h2>Roxy Browser</h2>
        <p>在本机 Roxy 的「API → API 配置」中开启本地 API，填写端口和密钥。</p>
      </div>
      {config && <span className={`settings-status ${config.configured ? 'connected' : 'pending'}`}>
        {config.configured ? '已配置' : '未配置'}
      </span>}
    </header>
    {!config && !error && <p role="status">正在读取 Roxy 配置…</p>}
    {config && <form className="roxy-connect-form" onSubmit={connect} onChange={() => { setMessage(''); setError(''); }}>
      <div className="device-fields">
        <label>API 端口
          <input type="number" min="1" max="65535" value={apiPort} required disabled={busy}
            onChange={event => setApiPort(event.target.value)} />
        </label>
        <label>API Key
          <input type="password" autoComplete="off" value={apiKey} required={!config.hasApiKey} disabled={busy}
            placeholder={config.hasApiKey ? '已保存，留空保留原密钥' : '粘贴 Roxy API Key'}
            onChange={event => setApiKey(event.target.value)} />
        </label>
      </div>
      <div className="device-actions">
        <button className="button primary" disabled={busy}>
          {busy ? '正在连接…' : config.configured ? '重新测试并保存' : '测试并连接'}
        </button>
        <span className="device-privacy"><LockSimple size={16} />测试通过后加密保存密钥</span>
      </div>
    </form>}
    {error && <div className="device-actions">
      <span role="alert">{error}</span>
      {!config && <button className="button ghost" onClick={() => setError('')}>重新读取</button>}
    </div>}
    {message && <p className="device-success" role="status">{message}</p>}
    <div className="device-note">
      <LinkSimple size={18} />
      <div>
        <strong>窗口绑定{config?.bindingCount > 0 && ` · 已绑定 ${config.bindingCount} 个端口`}</strong>
        <p>在「我的代理」中编辑代理，展开「高级设置」，选择「会话轮换」后绑定团队、项目和窗口。</p>
      </div>
      <button className="link-action" onClick={() => navigate('ports')}>我的代理 <ArrowRight /></button>
    </div>
  </section>;
}

function ManualBrowserAccess({ ports, navigate }) {
  const [selected, setSelected] = useState('');
  const [notice, setNotice] = useState(null);
  const available = ports.filter(port => port.enabled !== false && port.strategy !== 'session-round-robin');
  const current = available.find(port => String(port.port) === selected) || available[0];

  useEffect(() => {
    if (!notice) return;
    const timer = setTimeout(() => setNotice(null), 3000);
    return () => clearTimeout(timer);
  }, [notice]);

  return <section className="data-card device-setup">
    <div>
      <h2>普通浏览器</h2>
      <p>Chrome、Edge 等浏览器可手动接入。复制本机代理地址，填入代理扩展或系统代理设置。</p>
    </div>
    {current ? <div className="device-fields manual-proxy">
      <label>代理地址
        <Select ariaLabel="代理地址" value={current.port} onChange={value => { setSelected(value); setNotice(null); }}>
          {available.map(port => <option key={port.port} value={port.port}>
            {poolLabel(port, { address: true })}
          </option>)}
        </Select>
      </label>
      <ProxyAddressCopy key={current.port} port={current} onNotice={setNotice} />
    </div> : <div className="device-actions">
      <span>暂无可用地址，请先启用一个不使用会话轮换的代理。</span>
      <button className="link-action" onClick={() => navigate('ports')}>我的代理 <ArrowRight /></button>
    </div>}
    {notice && <p className={`device-copy ${notice.tone}`} role="status">{notice.text}</p>}
  </section>;
}

export function BrowserAccess({ ports, navigate }) {
  return <div className="page-stack">
    <RoxyAccess navigate={navigate} />
    <ManualBrowserAccess ports={ports} navigate={navigate} />
  </div>;
}
