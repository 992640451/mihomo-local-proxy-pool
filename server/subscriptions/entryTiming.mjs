import { isEntryAddress } from './entrySource.mjs'

// Timestamps are from the same host clock, including when Docker is on a different clock.
// Learn a phase per timer, never infer a route from the IP or the selected client node.
const tolerance = 1000
const distance = (time, phase, period) => Math.abs(time - phase - Math.round((time - phase) / period) * period)

function phaseOf(events, period) {
  const choices = []
  for (const { at } of events) {
    if (choices.some(x => distance(at, x.at, period) <= tolerance)) continue
    const slots = new Set()
    for (const e of events) {
      if (distance(e.at, at, period) <= tolerance) slots.add(Math.round((e.at - at) / period))
    }
    if (slots.size >= 3 && [...slots].some(i => slots.has(i + 1) && slots.has(i + 2))) {
      choices.push({ at, score: slots.size })
    }
  }
  choices.sort((a, b) => b.score - a.score)
  if (!choices.length || choices[0].score === choices[1]?.score) return null
  return choices[0].at
}

export class EntryTiming {
  constructor(targets) {
    this.routes = new Map()
    for (const target of targets) {
      if (!this.routes.has(target.port)) this.routes.set(target.port, { timers: [], events: [], last: 0 })
      this.routes.get(target.port).timers.push({ key: target.key, period: target.interval * 1000 })
    }
    this.ready = 0
    this.skipped = 0
    this.lastSeen = 0
  }

  collect(events, now) {
    if (!Number.isSafeInteger(now)) throw new Error('Missing host clock')
    for (const event of events) {
      const route = this.routes.get(event.port)
      if (!route || !Number.isSafeInteger(event.at) || event.at > now || event.at <= route.last) continue
      route.events.push(event)
      this.lastSeen = Math.max(this.lastSeen, event.at)
    }
    this.ready = 0
    const samples = []
    for (const route of this.routes.values()) {
      const { timers } = route
      const horizon = Math.max(...timers.map(t => t.period)) * 6
      route.events = route.events.filter(e => now - e.at <= horizon).sort((a, b) => a.at - b.at)
      // Discard a burst, never shrink it down to an apparently unique address.
      if (route.events.length > 256) {
        route.events = []
        route.last = now
        this.skipped++
        continue
      }
      for (const timer of timers) timer.phase = phaseOf(route.events, timer.period)
      if (timers.some(t => t.phase == null)) continue
      if (timers.some(t => !route.events.some(e => now - e.at < 2 * t.period + tolerance &&
        distance(e.at, t.phase, t.period) <= tolerance))) continue
      this.ready += timers.length
      for (const e of route.events) {
        if (e.at <= route.last || e.at > now - 2 * tolerance) continue
        route.last = e.at
        const due = timers.filter(t => distance(e.at, t.phase, t.period) <= tolerance)
        // Even if one TCP observation was missed, overlapping timers are unusable.
        if (due.length !== 1 || !isEntryAddress(e.ip) ||
            route.events.some(other => other !== e && Math.abs(other.at - e.at) <= 2 * tolerance)) {
          this.skipped++
          continue
        }
        samples.push({ key: due[0].key, ip: e.ip, at: e.at })
      }
    }
    return samples
  }
}
