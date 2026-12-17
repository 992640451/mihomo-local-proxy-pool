import test from 'node:test'
import assert from 'node:assert/strict'
import net from 'node:net'
import { once } from 'node:events'
import { createSession, summarize, types } from '../companion/session.mjs'

async function fixture(t, options = {}) {
  const defaults = { run: 'a'.repeat(24), port: 17900, rounds: 2, probe: async () => ({ countryCode:'DE' }) }
  const session = createSession({ ...defaults, ...options })
  t.after(() => session.stop())
  session.server.listen(0, '127.0.0.1')
  await once(session.server, 'listening')
  async function client() {
    const socket = net.connect(session.server.address().port,'127.0.0.1')
    await once(socket,'connect')
    socket.setTimeout(2500, () => socket.destroy())
    return (command, key = defaults.run) => new Promise((resolve, reject) => {
      const onClose = () => { socket.off('data',onData); resolve(null) }
      const onData = data => { socket.off('close',onClose); resolve(data.toString().trim().split(' ').at(-1)) }
      socket.once('error',reject)
      socket.once('close',onClose)
      socket.once('data',onData)
      socket.write(key + ' ' + command + '\n')
    })
  }
  return { session, client }
}

test('rejects a wrong session, arbitrary requests and success with missing protocol observations', async t => {
  const { session, client } = await fixture(t)
  assert.equal(await (await client())('0 START','b'.repeat(24)),null)
  assert.equal(await (await client())('1 T4'),null)
  assert.equal(await (await client())('0 START'),'-')
  assert.equal(await (await client())('1 http://example.invalid/'),null)
  assert.equal(await (await client())('1 S11111-20-0'),null)
  assert.equal(session.report().summary.received,0)
})

test('deduplicates retries, counts recovery and keeps provider responses private', async t => {
  let calls = 0
  const { session, client } = await fixture(t,{ drops:[1], probe: async opts => {
    assert.equal(opts.host,'127.0.0.1')
    assert.equal(opts.port,17900)
    calls++
    return {countryCode:'DE',ip:'192.0.2.21'}
  } })
  let send = await client()
  await send('0 START')
  assert.equal(await send('1 U4'),null)
  send = await client()
  for (const i of [1,2]) {
    for (const kind of types) assert.equal(await send(i+' '+kind),kind==='T4'?'DE':'-')
    assert.equal(await send(i+' T4'),'DE')
    assert.equal(await send(i+' S11111-25-1'),'-')
  }
  assert.equal(await send('2 DONE'),'-')
  await session.done
  const result = session.report()
  assert.equal(result.complete,true)
  assert.equal(result.summary.passed,2)
  assert.equal(result.summary.recovered,1)
  assert.equal(calls,2)
  assert.ok(!JSON.stringify(result).includes('192.0.2.21'))
})

test('a failed upstream check cannot pass as a successful egress test',async t => {
  const { session,client }=await fixture(t,{probe:async()=>{throw new Error('private detail')}})
  const send = await client()
  await send('0 START')
  assert.equal(await send('1 T4'),'XX')
  assert.equal(await send('1 S10000-70-0'),'-')
  const result=session.report()
  assert.equal(result.summary.egressOk,0)
  assert.equal(result.summary.egress,1)
  assert.equal(result.summary.passed,0)
  assert.equal(result.complete,false)
  assert.ok(!JSON.stringify(result).includes('private detail'))
})

test('reports latency percentiles and lost checks separately',() => {
  const r = summarize([{ms:90,flags:'11111'},{ms:12,flags:'01111'}],[],[{seq:1}],3)
  assert.deepEqual(r.roundMs,{p50:12,p95:90,max:90})
  assert.equal(r.passed,1)
  assert.equal(r.rounds,3)
  assert.equal(r.counts.T4,1)
  assert.equal(r.counts.DNS,2)
  assert.equal(r.recovered,0)
})

test('records independent Android HTTPS checks, including failures, only once per round', async t => {
  const { session,client } = await fixture(t)
  const send = await client()
  await send('0 START')
  await send('1 HDE-1234')
  await send('1 HDE-1234')
  await send('1 S00000-1-0')
  await send('2 HXX-4500')
  assert.deepEqual(session.report().deviceProbes, [
    { seq:1, ok:true, country:'DE', ms:1234 },
    { seq:2, ok:false, country:'XX', ms:4500 }
  ])
  assert.equal(session.report().probes.length,0)
})
