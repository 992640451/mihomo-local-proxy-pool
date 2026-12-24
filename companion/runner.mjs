import { localSerial } from '../server/devices/emulators.mjs'
import { randomBytes } from 'node:crypto'
import { once } from 'node:events'
import { mkdir, writeFile } from 'node:fs/promises'
import { setTimeout as delay } from 'node:timers/promises'
import { reverseTarget } from '../server/devices/adb.mjs'
import { checkLocalPort } from '../server/devices/service.mjs'
import { createSession } from './session.mjs'

export async function runLab({ serial, port, rounds, adb, signal, log = () => {}, consentMs = 240000, onFirstSample }) {
  let outcome
  if (!localSerial(serial) || !/^179\d\d$/.test(String(port))
      || !Number.isInteger(rounds) || rounds < 2 || rounds > 180) {
    throw new Error('Usage: node companion/run.mjs 127.0.0.1:DEVICE_PORT 179xx [rounds 2..180]')
  }
  const pkg = 'org.localprobe.ppmcompanion'
  const localPort = 28079
  const output = new URL('../.local/companion/', import.meta.url)
  const shell = command => adb.shell(serial, command)
  const existing = await adb.reverseList(serial)
  const proxy = await adb.getProxy(serial)
  const mappedPort = Number(/^127\.0\.0\.1:((?:17|27)9\d\d)$/.exec(proxy)?.[1])
  const checkPort = mappedPort && reverseTarget(existing,mappedPort) === 'tcp:' + port ? mappedPort : 0
  const vpnType = async () => (await shell('dumpsys vpn_management')).match(/Active vpn type: (-?\d+)/)?.[1]
  if (await vpnType() !== '-1') throw new Error('Active or unknown VPN. Leaving device unchanged.')
  if (reverseTarget(existing, localPort)) throw new Error('Diagnostic ADB port is already in use.')
  if (!(await shell('pm path ' + pkg)).startsWith('package:')) throw new Error('Install the diagnostic APK first.')
  await checkLocalPort(port)
  const run = randomBytes(12).toString('hex')
  const drops = rounds >= 6 ? [Math.floor(rounds/3), Math.floor(rounds*2/3)] : []
  let lastProgress
  const session = createSession({
    run, port, rounds, drops,
    onStart() { log('Test started'); lastProgress = Date.now() },
    onProgress(seq) {
      lastProgress = Date.now()
      if (seq === 1) onFirstSample?.()
      if (seq % 10 === 0 || seq === rounds) log('Round',seq,'/',rounds)
    }
  })
  let mapped = false, launched = false, deadline
  let hostPort
  const reportPath = new URL('run-' + Date.now() + '.json', output)
  try {
    session.server.listen(0,'127.0.0.1')
    await once(session.server,'listening')
    hostPort = session.server.address().port
    await adb.addReverse(serial,localPort,hostPort)
    mapped = true
    await shell('am start -S -n ' + pkg + '/.Dashboard --es run ' + run + ' --ei rounds ' + rounds + ' --ei checkPort ' + checkPort)
    launched = true
    log('Waiting for Android consent or test completion')
    await Promise.race([session.done, new Promise((_,reject) => {
      const launchedAt = Date.now()
      deadline = setInterval(() => {
        if (lastProgress && Date.now() - lastProgress > 35000) reject(new Error('No sample or completion for 35 seconds'))
        if (!lastProgress && Date.now() - launchedAt > consentMs) reject(new Error('Waiting for VPN permission timed out'))
      },1000)
      if (signal.aborted) reject(new Error('Interrupted'))
      signal.addEventListener('abort', () => reject(new Error('Interrupted')), { once:true })
    })])
    await delay(500)
  } finally {
    clearInterval(deadline)
    const report = session.report()
    session.stop()
    const cleanup = {}
    if (launched && !report.complete) await shell('am force-stop ' + pkg).catch(() => {})
    if (mapped) {
      try {
        if (reverseTarget(await adb.reverseList(serial),localPort) === 'tcp:' + hostPort)
          await adb.removeReverse(serial,localPort)
        cleanup.mappingRemoved = reverseTarget(await adb.reverseList(serial),localPort) !== 'tcp:' + hostPort
      } catch { cleanup.mappingRemoved = false }
    }
    try {
      for (let retry = 0; retry < 8; retry++) {
        cleanup.vpnInactive = await vpnType() === '-1'
        if (cleanup.vpnInactive) break
        await delay(250)
      }
      cleanup.originalProxyUnchanged = await adb.getProxy(serial) === proxy
      cleanup.originalMappingsUnchanged = await adb.reverseList(serial) === existing
    } catch { cleanup.verified = false }
    await mkdir(output, {recursive:true})
    await writeFile(reportPath,JSON.stringify({...report,cleanup},null,2))
    const s = report.summary
    const expected = 1 + Math.ceil(rounds / 10)
    const phoneOK = report.deviceProbes.filter(p => p.ok).length
    const passed = report.complete && s.passed === rounds && s.faults === drops.length && s.recovered === drops.length
      && s.egressOk === expected && (!checkPort || phoneOK === expected) && !Object.values(cleanup).includes(false)
    outcome = {
      reportPath, passed, summary: s, cleanup, durationMs: report.durationMs,
      deviceHttps: checkPort ? phoneOK + '/' + expected : 'not tested',
      deviceCountries: [...new Set(report.deviceProbes.filter(p => p.ok).map(p => p.country))]
    }
  }
  return outcome
}
