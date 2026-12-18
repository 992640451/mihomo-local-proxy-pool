import assert from 'node:assert/strict'
import { createServer } from 'node:http'
import { once } from 'node:events'
import { randomBytes, scryptSync } from 'node:crypto'
import { mkdir, readFile, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { execFile } from 'node:child_process'
import { promisify } from 'node:util'
import { fileURLToPath } from 'node:url'

export async function verifyEntries(manager) {
  const monitor = manager.entries
  let sampling = 0, stopped = 0
  monitor.source = {
    poll({checkOnly}) {
      if (!checkOnly) sampling++
      return {version:1,state:checkOnly ? 'installed' : 'watching',device:'fixture',network:'fixture',
        epoch:'test',now:Date.now(),events:[]}
    },
    close() { stopped++ },
  }
  manager.subscriptions.fetchOptions.request = async () => new Response(JSON.stringify({ proxies: [
    {type:'trojan',name:'Test target',server:'qa.freecatnodles.com',port:20252,sni:'example.invalid',password:'test-secret'},
  ] }))
  await manager.execute({action:'import',name:'entry',source:'https://frontsubapi.miaowuppaa.com/api/v1/client/subscribe?token=fixture'})
  const snapshot = await manager.snapshot()
  const id = snapshot.entries[0].id, extra = [snapshot.nodes.find(n => n.providerId === id).id]
  const config = await readFile(manager.options.configPath)
  await monitor.request()
  assert.equal(sampling,0)
  await manager.execute({action:'saveEntry',id,enabled:true,speed:'fast',extra})
  assert.match(manager.entry.script,/PPM entry observation/)
  assert.doesNotMatch(manager.entry.script,/test-secret|freecatnodles/)
  assert.equal(manager.entry.state,'watching')
  await manager.execute({action:'sample',id})
  assert.ok(sampling >= 2)
  await manager.execute({action:'saveEntry',id,enabled:false,speed:'balanced',extra})
  assert.ok(stopped)
  assert.deepEqual(await readFile(manager.options.configPath),config)
  console.log('PASS opt-in entry observation, script and disable without live core edits')
}

async function api(route,secret,method='GET',input) {
  return fetch('http://127.0.0.1:29780/api/' + route,{
    method, headers:{...(secret ? {Authorization:'Bearer ' + secret}:{}),'Content-Type':'application/json'},
    body:input ? JSON.stringify(input) : undefined,
  })
}

export async function verifyFeatures({ command, until, request, listening, ids, port, pool, root, profile, native }) {
  assert.equal(await listening(29780),false)
  let s = await command({action:'diagnose'})
  assert.ok(s.checks.length >= 15)
  assert.deepEqual(s.checks.filter(c => c.status !== 'ok'),[])
  await command({action:'settings',theme:'dark',scheduled:false,interval:900})
  await command('capture 7')
  await command({action:'settings',theme:'light',scheduled:false,interval:600})
  await command({action:'api',enabled:true})
  const read = (await command({action:'token',name:'QA read',scopes:['read']})).once
  s = await command({action:'snapshot'})
  assert.equal(s.once,null)
  assert.equal((await api('v1/ports')).status,401)
  assert.equal((await api('v1/ports',read)).status,200)
  const cli = await promisify(execFile)(fileURLToPath(new URL(native ? 'ppm.exe' : 'runtime/node.exe',root)),
    native ? ['ports','list'] : [fileURLToPath(new URL('app/cli.mjs',root)),'ports','list'],{
      windowsHide:true,env:{...process.env,PPM_API_URL:'http://127.0.0.1:1',PPM_API_TOKEN:read},
    })
  assert.match(cli.stdout,new RegExp(String(port)))
  assert.equal((await api('v1/ports/'+port,read,'DELETE')).status,403)
  assert.equal((await api('tokens',read)).status,403)
  await command({action:'revoke',id:s.tokens[0].id})
  assert.equal((await api('v1/ports',read)).status,401)
  const token = (await command({action:'token',name:'QA ports',scopes:['ports:write']})).once
  const config = {nodeIds:ids, strategy:'session-round-robin',protocol:'Mixed',enabled:true,
    strategyOptions:{healthCheckUrl:'http://example.invalid/test',timeoutMs:1800}}
  const put = await api('v1/ports/'+port,token,'PUT',config)
  assert.equal(put.status,200, await put.text())
  const begin = await command({action:'begin',port})
  assert.equal(begin.pools[0].session,'active')
  assert.equal(await request(),'first')
  await command({action:'removePool',port},true)
  await command({action:'end',id:begin.pools[0].sessionId,port})
  const next = await command({action:'begin',port})
  assert.equal(await request(),'second')
  await command({action:'end',id:next.pools[0].sessionId,port})
  console.log('PASS diagnostics, API read/write scopes, revoke, session rotation and forwarding')

  let running = false, synced = false
  const browser = createServer(async (req,res) => {
    const url = req.url.split('?')[0]
    let body = ''
    for await (const chunk of req) body += chunk
    const data = {
      '/browser/workspace':{rows:[{id:'team',name:'测试团队'}]},
      '/browser/list_v3':{rows:[{dirId:'window',windowName:'兼容测试'}]},
      '/browser/connection_info': running ? [{dirId:'window'}] : [],
    }
    if (url === '/browser/mdf') synced = JSON.parse(body).proxyInfo.port === String(port)
    if (url === '/browser/open') running = true
    res.end(JSON.stringify({code:req.headers.token === 'test-key' ? 0 : 401,data:data[url] || {}}))
  })
  browser.listen(0,'127.0.0.1')
  await once(browser,'listening')
  try {
    s = await command({action:'roxyConnect',apiPort:browser.address().port,apiKey:'test-key'})
    assert.equal(s.workspaces[0].workspaceId,'team')
    s = await command({action:'windows',workspaceId:'team'})
    await command({action:'bind',port,id:s.windows[0].dirId,workspaceId:'team',syncProxy:true})
    s = await command({action:'openBrowser',port})
    assert.ok(running && synced)
    assert.equal(s.pools[0].browserState,'running')
    for (const page of [4,5,6]) await command('capture ' + page)
    running = false
    await until(async () => !(await command({action:'snapshot'})).pools[0].session)
    await command({action:'unbind',port})
  } finally { browser.close() }
  await command({action:'api',enabled:false})
  assert.equal(await listening(29780),false)
  await command(pool)
  console.log('PASS simulated Roxy connection, binding, open, exit and automatic release')
  if (!native) await verifyStaging(root,profile)
  else {
    const { verifyRecovery } = await import('../m4/verify.mjs')
    await verifyRecovery({command,api,port,ids,root,profile})
    await verifyStaging(root,profile,true)
  }
}

async function verifyStaging(root,profile,native=false) {
  const app = native ? new URL('../../../',import.meta.url) : new URL('app/',root)
  const { openStores } = await import(new URL('server/runtime/stores.mjs',app))
  const { resolveConfig } = await import(new URL('server/runtime/config.mjs',app))
  const stage = native ? (source,dest,config) => promisify(execFile)(fileURLToPath(new URL('ProxyPortManager.exe',root)),
    ['--stage',source,dest,config],{windowsHide:true}) : (await import(new URL('migration.mjs',app))).stage
  const { DatabaseSync } = await import('node:sqlite')
  const source = path.join(profile,'fixture')
  await mkdir(source)
  const key = randomBytes(32).toString('base64')
  const stateFile = path.join(source,'embedded-core.json')
  const config = resolveConfig({SUBSCRIPTION_MODE:'native',SUBSCRIPTION_MASTER_KEY:key,
    SUBSCRIPTION_DB:path.join(source,'subscriptions.sqlite'),AUTH_SESSION_DB:path.join(source,'sessions.sqlite'),
    EMBEDDED_CORE_ENABLED:'true',EMBEDDED_CORE_STATE_PATH:stateFile})
  const stores = openStores(config)
  const configFile = path.join(source,'config.env')
  try {
    const {SubscriptionService} = await import(new URL('server/subscriptions/service.mjs',app))
    const service = new SubscriptionService({store:stores.subscriptionStore})
    await service.create({name:'fixture',content:JSON.stringify({proxies:[1,2].map(i => ({
      type:'http',name:'local'+i,server:'127.0.0.1',port:29900+i}))})})
    const nodeIds = stores.subscriptionStore.definitions().map(n => n.id)
    await writeFile(stateFile,JSON.stringify({version:2,ports:{17901:{strategy:'session-round-robin',protocol:'Mixed',enabled:true,nodeIds}}}))
    stores.tokenStore.create({name:'read',scopes:['read']})
    stores.roxyStore.saveConfig({apiPort:50000,apiKey:'test-only'})
    stores.roxyStore.saveBinding(17901,{workspaceId:'test',dirId:'dir',windowName:'window'})
    const session = stores.proxySessionStore.create(17901,'fixture-01','test')
    stores.proxySessionStore.save({...session,state:'active',nodeId:nodeIds[0]})
    stores.proxySessionStore.save({...session,state:'ended',nodeId:nodeIds[0]})
    await writeFile(configFile,'SUBSCRIPTION_MASTER_KEY='+key+'\nAUTH_USERNAME=fixture\nAUTH_PASSWORD_SALT=testing\nAUTH_PASSWORD_SCRYPT='+
      scryptSync('test-password','testing',64).toString('hex'))
  } finally { stores.close() }
  const dest = path.join(profile,'candidate')
  let localKey = randomBytes(32).toString('base64')
  await stage(source,dest,configFile,localKey)
  if (native) {
    const { unprotect } = await import('../m4/verify.mjs')
    localKey = await unprotect(path.join(dest,'master.dpapi'))
    const { SecretBox } = await import('../../../server/subscriptions/crypto.mjs')
    const db = new DatabaseSync(path.join(dest,'browser-integrations.sqlite'),{readOnly:true})
    try { assert.equal(new SecretBox(localKey).decrypt(db.prepare('SELECT api_key_encrypted FROM roxy_config').get().api_key_encrypted),'test-only') }
    finally {db.close()}
  }
  const { DesktopAccount } = native ? await (await import('../m4/verify.mjs')).referenceAccount() : await import(new URL('account.mjs',app))
  const account = new DesktopAccount(dest,localKey)
  assert.equal(await account.authorize({action:'start'}),false)
  assert.equal(await account.authorize({action:'login',username:'fixture',password:'wrong'}),false)
  assert.equal(await account.authorize({action:'login',username:'fixture',password:'test-password',remember:true}),true)
  assert.equal(await new DesktopAccount(dest,localKey).authorize({action:'start'}),true)
  await assert.rejects(stage(source,dest,configFile,key))
  for (const [dbName,table] of [['proxy-sessions','proxy_session_cursor'],['browser-integrations','roxy_bindings'],['proxy-sessions','proxy_sessions']]) {
    const db = new DatabaseSync(path.join(dest,dbName+'.sqlite'),{readOnly:true})
    try { assert.equal(db.prepare('SELECT port FROM '+table).get().port,29600) } finally { db.close() }
  }
  console.log('PASS cold staging with nonempty browser bindings, tokens, proxy sessions and cursor')
}
