import { spawn } from 'node:child_process'
import { createHash, randomBytes } from 'node:crypto'
import { mkdir, mkdtemp, readFile, writeFile, rm, copyFile, rename, lstat } from 'node:fs/promises'
import { DatabaseSync } from 'node:sqlite'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { inventory, snapshot, restoreSnapshot, readJson, writeJson } from './server/updates/files.mjs'
import { parseEnv } from './server/runtime/paths.mjs'
import { SecretBox } from './server/subscriptions/crypto.mjs'
import { SubscriptionStore } from './server/subscriptions/store.mjs'
import { RoxyIntegrationStore } from './server/browser/roxyStore.mjs'
import { validateEmbeddedCoreState } from './server/embeddedCore.mjs'
import { normalizeApiScopes } from './shared/apiScopes.js'
import { DesktopAccount } from './account.mjs'

const databases = ['subscriptions','sessions','audit','observability','api-tokens','proxy-sessions','browser-integrations']
const documents = ['embedded-core.json','devices.json','entry-sync.json','entry-observations.json','ziyoumao-hosts.json']
const hash = data => createHash('sha256').update(data).digest('hex')
function check(value, safe) { if (!value) throw Object.assign(new Error(safe), {safe}) }

// Sent on stdin to the running app container. The only writable files are
// private, transient SQLite online backups in tmpfs, never the live volume.
async function capture(databases, documents) {
  const { DatabaseSync, backup } = await import('node:sqlite')
  const { readFile, mkdtemp, rm } = await import('node:fs/promises')
  const { createHash } = await import('node:crypto')
  const temp = await mkdtemp('/dev/shm/ppm-read-')
  const handles = []
  const files = {}
  const read = name => readFile('/data/' + name).catch(e => { if (e.code !== 'ENOENT') throw e })
  const version = db => db.prepare('PRAGMA data_version').get().data_version
  try {
    for (const name of databases) {
      const file = name + '.sqlite'
      const db = new DatabaseSync('/data/' + file, {readOnly:true})
      db.exec('PRAGMA query_only=ON; PRAGMA trusted_schema=OFF')
      handles.push({file,db,start:version(db)})
    }
    for (const file of documents) files[file] = await read(file)
    for (const {db,file} of handles) {
      const copy = temp + '/' + file
      await backup(db,copy,{rate:128})
      files[file] = await readFile(copy)
      await rm(copy)
    }
    for (const file of documents) {
      const next = await read(file)
      if (next ? !next.equals(files[file] || Buffer.alloc(0)) : files[file]) throw Error('Changed')
    }
    if (handles.some(h => version(h.db) !== h.start)) throw Error('Changed')
    const output = {}
    for (const [name,bytes] of Object.entries(files)) {
      if (bytes) output[name] = {sha:createHash('sha256').update(bytes).digest('hex'),data:bytes.toString('base64')}
    }
    const key = process.env.SUBSCRIPTION_MASTER_KEY || process.env.EMBEDDED_CORE_SECRET
    // Private child stream only. Neither key is placed in a file or command line.
    process.stdout.write(JSON.stringify({output,key,browserKey:process.env.BROWSER_INTEGRATION_MASTER_KEY || key}))
  } finally {
    for (const h of handles) h.db.close()
    await rm(temp,{recursive:true,force:true})
  }
}

async function onlineCopy(directory) {
  const docker = path.join(process.env.ProgramFiles,'Docker','Docker','resources','bin','docker.exe')
  const child = spawn(docker,['exec','-i','proxy-port-manager','node','--input-type=module','-'],
    { windowsHide:true,stdio:['pipe','pipe','ignore'],timeout:40000 })
  const bytes = []
  const done = new Promise((resolve,reject) => {
    child.on('error',reject)
    child.stdin.on('error',reject)
    child.once('close',resolve)
  })
  let length = 0
  child.stdout.on('data',chunk => {
    length += chunk.length
    if (length > 128 * 1024 * 1024) child.kill()
    else bytes.push(chunk)
  })
  child.stdin.end('await (' + capture.toString() + ')(' + JSON.stringify(databases) + ',' + JSON.stringify(documents) + ')')
  check(await done === 0,'在线快照不可用或源数据有变化，请稍后重试。')
  const {output,key,browserKey} = JSON.parse(Buffer.concat(bytes).toString('utf8'))
  for (const file of [...databases.map(n => n + '.sqlite'),...documents]) {
    if (!output[file]) continue
    const data = Buffer.from(output[file].data,'base64')
    check(hash(data) === output[file].sha,'副本摘要不一致。')
    await writeFile(path.join(directory,file),data,{flag:'wx'})
  }
  return {key,browserKey}
}

function useDb(dir, name, operation) {
  const db = new DatabaseSync(path.join(dir,name + '.sqlite'),{allowExtension:false})
  try {
    db.exec('PRAGMA trusted_schema=OFF; PRAGMA foreign_keys=ON')
    return operation(db)
  } finally { db.close() }
}

function inspect(dir) {
  const tables = ['subscriptions','sessions','audit_events','observations','api_tokens','proxy_sessions','roxy_bindings']
  return databases.map((name,i) => useDb(dir,name,db => {
    check(db.prepare('PRAGMA user_version').get().user_version === 1,name + ' 结构版本不匹配。')
    check(db.prepare('PRAGMA integrity_check').get().integrity_check === 'ok' &&
      !db.prepare('PRAGMA foreign_key_check').get(),name + ' 未通过完整性检查。')
    return db.prepare('SELECT count(*) n FROM ' + tables[i]).get().n
  }))
}

function rekey(db, oldKey, newKey, fields) {
  const before = new SecretBox(oldKey), after = new SecretBox(newKey)
  db.exec('BEGIN IMMEDIATE')
  for (const [table,column] of fields) {
    const update = db.prepare('UPDATE ' + table + ' SET ' + column + '=? WHERE rowid=?')
    for (const row of db.prepare('SELECT rowid rid,' + column + ' value FROM ' + table).all()) {
      update.run(after.encrypt(before.decrypt(row.value)),row.rid)
    }
  }
  db.exec('COMMIT')
}

async function transform(dir, keys, targetKey) {
  const counts = inspect(dir)
  const source = await readJson(path.join(dir,'embedded-core.json'))
  check(source?.ports,'缺少原始端口配置。')
  const mapping = new Map(Object.keys(source.ports).map((p,i) => [Number(p),29600+i]))
  check(mapping.size <= 100,'代理池数量超过隔离范围。')
  const map = p => {
    const next = mapping.get(Number(p))
    check(next,'历史会话或浏览器绑定缺少对应端口。')
    return next
  }
  // Retain ended sessions and historical cursors for since-deleted pools.
  // Never attach such history to a different active pool by accident.
  const historical = p => {
    if (mapping.has(p)) return map(p)
    check(![...mapping.values()].includes(p),'历史端口与新映射冲突。')
    return p
  }
  useDb(dir,'subscriptions',db => rekey(db,keys.key,targetKey,[
    ['subscriptions','url_encrypted'],['subscription_snapshots','content_encrypted'],['subscription_nodes','raw_encrypted'],
  ]))
  useDb(dir,'browser-integrations',db => {
    rekey(db,keys.browserKey,targetKey,[['roxy_config','api_key_encrypted']])
    db.exec('UPDATE roxy_bindings SET port=-port')
    for (const {port} of db.prepare('SELECT port FROM roxy_bindings').all()) {
      db.prepare('UPDATE roxy_bindings SET port=? WHERE port=?').run(map(-port),port)
    }
  })
  const cursors = useDb(dir,'proxy-sessions',db => {
    const rows = db.prepare('SELECT * FROM proxy_session_cursor').all()
    db.exec('DELETE FROM proxy_session_cursor; UPDATE proxy_sessions SET port=-port')
    for (const row of rows) {
      db.prepare('INSERT INTO proxy_session_cursor VALUES(?,?)').run(historical(row.port),row.node_id)
    }
    for (const row of db.prepare('SELECT * FROM proxy_sessions').all()) {
      const item = JSON.parse(row.record)
      check(item.port === -row.port && item.state === row.state,'会话索引不匹配。')
      item.port = item.state === 'ended' ? historical(item.port) : map(item.port)
      db.prepare('UPDATE proxy_sessions SET port=?,record=? WHERE session_id=?').run(item.port,JSON.stringify(item),row.session_id)
    }
    return rows.length
  })
  useDb(dir,'observability',db => {
    for (const row of db.prepare("SELECT id,target_id FROM observations WHERE kind='port'").all()) {
      const p = Number(row.target_id)
      if (Number.isInteger(p)) db.prepare('UPDATE observations SET target_id=? WHERE id=?').run(String(historical(p)),row.id)
    }
  })
  useDb(dir,'api-tokens',db => {
    for (const token of db.prepare('SELECT scopes FROM api_tokens').all()) normalizeApiScopes(JSON.parse(token.scopes))
  })
  const store = new SubscriptionStore({filename:path.join(dir,'subscriptions.sqlite'),masterKey:targetKey})
  let nodes, pools
  try {
    store.exportRecovery()
    const ids = new Set(store.definitions({includeDisabled:true,includeOrphaned:true}).map(n => n.id))
    nodes = store.definitions().length
    validateEmbeddedCoreState(source,ids,{portRanges:''})
    const ports = Object.fromEntries(Object.entries(source.ports).map(([p,value]) => [map(p),{...value,port:map(p)}]))
    pools = validateEmbeddedCoreState({version:2,ports},ids,{portRanges:'29600-29699'})
    for (const [p,value] of Object.entries(source.ports)) {
      const target = pools.ports[map(p)]
      check(target.strategy === value.strategy && target.protocol === value.protocol &&
        JSON.stringify(target.nodeIds) === JSON.stringify(value.nodeIds),'代理池策略或节点顺序不一致。')
    }
  } finally { store.close() }
  const browser = new RoxyIntegrationStore({filename:path.join(dir,'browser-integrations.sqlite'),masterKey:targetKey})
  try {
    browser.config({secrets:true})
    for (const binding of browser.bindings()) {
      check(pools.ports[binding.port]?.strategy === 'session-round-robin','浏览器绑定指向不支持的代理池。')
    }
  } finally { browser.close() }
  await writeJson(path.join(dir,'pools.json'),pools)
  // Preserve old records for inspection without taking ownership of any device.
  for (const file of ['devices.json','embedded-core.json','entry-observations.json']) {
    if (await readJson(path.join(dir,file))) await rename(path.join(dir,file),path.join(dir,'source-'+file))
  }
  const after = inspect(dir)
  check(counts.every((n,i) => n === after[i]),'迁移前后数据库记录数不同。')
  const ports = [...mapping].map(([p,q]) => p + ' → ' + q + ' (' + pools.ports[q].strategy + ')')
  return '七个数据库完整性、解密及权限检查通过\n' +
    databases.map((n,i) => n + '  ' + counts[i]).join('   ·   ') +
    '\n可用节点 ' + nodes + '，会话游标 ' + cursors + '\n' + ports.join('     ')
}

export async function rehearse(directory) {
  const root = await mkdtemp(path.join(directory,'rehearsal-'))
  const data = path.join(root,'data'), backup = path.join(root,'backup')
  try {
    await mkdir(data)
    const keys = await onlineCopy(data)
    const manifest = await snapshot([data],backup)
    const report = await transform(data,keys,randomBytes(32).toString('base64'))
    await restoreSnapshot([data],backup,path.join(root,'changed'))
    check(JSON.stringify(await inventory(data)) === JSON.stringify(manifest[0].files),'回退摘要与原始快照不一致。')
    return report + '\n已在临时目录回退并逐文件核对摘要。当前桌面数据和 Docker 保持原样。'
  } finally { await rm(root,{recursive:true,force:true,maxRetries:4}) }
}

// Offline staging accepts a cold backup and a fresh target. It does not switch
// the running desktop instance, edit the source or enable any background tasks.
export async function stage(source, destination, configFile, key, protectedKey) {
  check(!await lstat(destination).catch(e => { if (e.code !== 'ENOENT') throw e }),'目标目录已存在。')
  const env = parseEnv(await readFile(configFile,'utf8'))
  const master = env.SUBSCRIPTION_MASTER_KEY || env.EMBEDDED_CORE_SECRET || env.MIHOMO_CONTROLLER_SECRET
  const temp = await mkdtemp(path.join(path.dirname(destination),'stage-'))
  try {
    for (const file of [...databases.map(n => n + '.sqlite'),...documents]) {
      const filename = path.join(source,file)
      const info = await lstat(filename).catch(e => { if (e.code !== 'ENOENT') throw e })
      if (!info && documents.includes(file)) continue
      check(info?.isFile(),'冷备文件缺失或不是普通文件。')
      await copyFile(filename,path.join(temp,file))
      if (file.endsWith('.sqlite')) {
        const wal = filename+'-wal'
        const stat = await lstat(wal).catch(e => { if (e.code !== 'ENOENT') throw e })
        if (stat?.isFile()) await copyFile(wal,path.join(temp,file+'-wal'))
      }
    }
    const report = await transform(temp,{key:master,browserKey:env.BROWSER_INTEGRATION_MASTER_KEY || master},key)
    if (env.AUTH_USERNAME || env.AUTH_PASSWORD_SALT || env.AUTH_PASSWORD_SCRYPT) {
      check(env.AUTH_USERNAME && env.AUTH_PASSWORD_SALT && /^[0-9a-f]{128}$/i.test(env.AUTH_PASSWORD_SCRYPT),'登录配置不完整。')
      await new DesktopAccount(temp,key).save({username:env.AUTH_USERNAME,passwordHash:env.AUTH_PASSWORD_SCRYPT,
        passwordSalt:env.AUTH_PASSWORD_SALT,version:env.AUTH_SESSION_VERSION || '1'})
    }
    if (protectedKey) await writeFile(path.join(temp,'master.dpapi'),protectedKey,{flag:'wx'})
    useDb(temp,'observability',db => {
      const current = db.prepare("SELECT value FROM observation_meta WHERE key='settings'").get()
      if (current) db.prepare("UPDATE observation_meta SET value=? WHERE key='settings'").run(JSON.stringify({...JSON.parse(current.value),enabled:false}))
    })
    await rename(temp,destination)
    return report
  } finally { await rm(temp,{recursive:true,force:true,maxRetries:4}) }
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  try {
    const [source,destination,config] = process.argv.slice(2)
    const input = []
    for await (const chunk of process.stdin) input.push(chunk)
    const [key,blob] = Buffer.concat(input).toString().trim().split(/\s+/)
    check(Buffer.from(key,'base64').length === 32 && blob,'缺少新密钥。')
    console.log(await stage(source,destination,config,key,Buffer.from(blob,'base64')))
  } catch (error) { console.error(error.safe || '冷备转换失败，请检查文件和部署密钥。'); process.exitCode = 1 }
}
