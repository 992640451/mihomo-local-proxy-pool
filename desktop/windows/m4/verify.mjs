import assert from 'node:assert/strict'
import { readFile, readdir } from 'node:fs/promises'
import { promisify } from 'node:util'
import { execFile } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { fileURLToPath } from 'node:url'
import { decryptRecoveryPayload,encryptRecoveryPayload } from '../../../server/recovery/crypto.mjs'
import { parseSubscription } from '../../../server/subscriptions/parser.mjs'

export async function referenceAccount() {
  // M2's source imports refer to the staged app. Resolve the same modules
  // against the checkout without building or altering any previous release.
  const text=await readFile(new URL('../m2/account.mjs',import.meta.url),'utf8')
  const source=text.replaceAll("'./server/","'"+new URL('../../../server/',import.meta.url).href)
  return import('data:text/javascript;base64,'+Buffer.from(source).toString('base64'))
}

export async function unprotect(file) {
  const script="Add-Type -AssemblyName System.Security;[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($env:QA_MASTER),$null,'CurrentUser'))"
  const {stdout}=await promisify(execFile)('powershell.exe',['-NoProfile','-NonInteractive','-Command',script],{
    env:{...process.env,QA_MASTER:file},windowsHide:true,
  })
  return stdout.trim()
}

export async function verifyRecovery({command,api,port,ids,root}) {
  const files=await readdir(fileURLToPath(root),{recursive:true})
  assert.deepEqual(files.filter(name=>/(?:node\.exe|\.mjs|node_modules|worker\.js|entrySampler\.ps1)/i.test(name)),[])
  await command({action:'api',enabled:true})
  const key=(await command({action:'token',name:'native recovery',scopes:['ports:write','subscriptions:write']})).once
  assert.equal((await api('v1/runtime',key)).status,200)
  const spec=await (await api('v1/openapi.json',key)).json()
  assert.equal(spec.openapi,'3.1.1')
  for(const strategy of ['fallback','url-test','consistent-hashing','round-robin']){
    const res=await api('v1/ports/'+port,key,'PUT',{nodeIds:ids,strategy,protocol:'Mixed',enabled:true,
      strategyOptions:{healthCheckUrl:'http://example.invalid/test',timeoutMs:1500}})
    assert.equal(res.status,200,strategy)
    assert.equal((await res.json()).strategy,strategy)
  }
  await command({action:'savePool',port,strategy:'select',ids:[ids[1]],enabled:true,protocol:'Mixed',edit:true})
  console.log('PASS native runtime, OpenAPI, fallback, url-test and load balancing modes')
  const password=randomBytes(16).toString('hex')
  const post=async (action,body,expected=200)=>{
    const res=await api('v1/config/'+action,key,'POST',{password,...body})
    const data=await res.json()
    assert.equal(res.status,expected,action+' '+(data.error?.message || ''))
    return data
  }
  const backup=await post('export')
  const payload=await decryptRecoveryPayload(backup,password)
  assert.equal(payload.data.ports.ports[port].nodeIds[0],ids[1])
  const sub=payload.data.subscriptions[0]
  const parsed=parseSubscription(sub.snapshot.content,{subscriptionId:sub.id})
  assert.deepEqual(parsed.nodes.map(n=>n.id).sort(),ids.slice().sort())
  const recoveryPackage=await encryptRecoveryPayload(payload,password)
  await post('plan',{recoveryPackage,password:'bad-password'},400)
  const first=await post('plan',{recoveryPackage})
  assert.equal(first.canApply,true)
  await command({action:'renameSubscription',id:sub.id,name:'changed'})
  await post('apply',{recoveryPackage,planToken:first.planToken},409)
  const next=await post('plan',{recoveryPackage})
  await post('apply',{recoveryPackage,planToken:next.planToken})
  assert.equal((await command({action:'snapshot'})).subscriptions[0].name,sub.name)
  await post('apply',{recoveryPackage,planToken:next.planToken},409)
  await command({action:'api',enabled:false})
  console.log('PASS native payload, stable IDs, cross-runtime recovery encryption, stale and replayed plan refusal')
}
