import test from 'node:test'
import assert from 'node:assert/strict'
import { diagnoseDevice } from '../server/devices/diagnostics.mjs'

const serial = '127.0.0.1:16384'
const reply = (ip, country_code) => 'HTTP/1.0 200 OK\r\r\n\r\r\n'+JSON.stringify({ip,country_code})
function fixture() {
  const calls = []
  const adb = {
    getProxy: async () => '127.0.0.1:27903',
    reverseList: async () => 'host tcp:27903 tcp:17903',
    command: async (args, timeout, request) => {
      calls.push({args,request})
      return args.at(-1) === '80' ? reply('192.0.2.1','HK') : reply('192.0.2.2','BR')
    }
  }
  return {calls,adb,run: () => diagnoseDevice(adb,serial,17903,'compare')}
}

test('compare native and proxy paths with fixed targets, without returning raw IP addresses', async () => {
  const {run,calls}=fixture()
  const r=await run()
  assert.deepEqual([r.comparison,r.ordinary,r.proxied],['different','HK','BR'])
  assert.ok(!JSON.stringify(r).includes('192.0.2'))
  assert.deepEqual(calls.map(c => c.args.slice(-2)),[['ipwho.is','80'],['127.0.0.1','27903']])
  assert.match(calls[1].request,/GET http:\/\/ipwho\.is\//)
})
test('compare the address even when countries match, partial failures stay unknown',async () => {
  const {adb,run}=fixture()
  adb.command=async args=>reply(args.at(-1)==='80'?'192.0.2.1':'192.0.2.2','US')
  assert.equal((await run()).comparison,'different')
  adb.command=async()=>reply('192.0.2.3','US')
  assert.equal((await run()).comparison,'same')
  adb.command=async args=>args.at(-1)==='80'?'HTTP/1.0 403':reply('192.0.2.2','US')
  const result=await run()
  assert.equal(result.comparison,'unknown')
  assert.equal(result.ordinary,null)
  assert.equal(result.proxied,'US')
})
test('reject a changed mapping and never probe an arbitrary address', async () => {
  const {adb,run,calls}=fixture()
  adb.getProxy=async()=> 'proxy.invalid:17903'
  await assert.rejects(run,{code:'DEVICE_POOL_MISMATCH'})
  assert.equal(calls.length,0)
  let changed=false
  adb.getProxy=async()=>{ if(changed) return ':0'; changed=true; return '127.0.0.1:27903' }
  await assert.rejects(run,{code:'DEVICE_MAPPING_CHANGED'})
})
test('require a local target and a recognized APK before starting the lab',async () => {
  const {adb}=fixture()
  await assert.rejects(diagnoseDevice(adb,'usb',17903,'lab'),{code:'LAB_UNSUPPORTED'})
  await assert.rejects(diagnoseDevice(adb,serial,12345,'compare'),{code:'INVALID_DIAGNOSTIC'})
  adb.shell=async()=> ''
  await assert.rejects(diagnoseDevice(adb,serial,17903,'lab'),{code:'LAB_NOT_INSTALLED'})
})

test('independent HTTPS and TCP results are separate from the shell check and contain no raw output', async () => {
  const { adb,run } = fixture()
  const manifest = 'instrumentation:org.localprobe.pathcheck/.PathCheck (target=org.localprobe.pathcheck)'
  let response = 'INSTRUMENTATION_RESULT: ppm_https=BR\r\nINSTRUMENTATION_RESULT: ppm_socket=HK\r\nINSTRUMENTATION_RESULT: ppm_vpn=no\r\nextra=private\r\nINSTRUMENTATION_CODE: -1'
  adb.shell = async (_, command) => command.startsWith('pm list') ? manifest : response
  assert.deepEqual((await run()).app, { https:'BR', socket:'HK', vpn:'no', status:'different' })
  response = response.replace('=HK','=BR')
  assert.equal((await run()).app.status,'same')
  response = response.replace('ppm_socket=BR','ppm_socket=unknown')
  assert.equal((await run()).app.status,'unknown')
  response = 'INSTRUMENTATION_FAILED'
  assert.deepEqual((await run()).app,{ status:'unknown' })
})

test('missing or unavailable optional app keeps the ordinary and mapped probes usable', async () => {
  const {adb,run} = fixture()
  adb.shell = async () => ''
  assert.equal((await run()).app,null)
  adb.shell = async () => { throw new Error('offline') }
  const result = await run()
  assert.equal(result.app.status,'unknown')
  assert.equal(result.comparison,'different')
})
