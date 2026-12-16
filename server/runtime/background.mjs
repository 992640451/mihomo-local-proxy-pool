// A slow transition must finish before a new maintenance check can resume work.
export function createBackgroundTasks({ subscriptionService, observationService, deviceService, roxyService, entrySync, inMaintenance }) {
  let enabled = false
  let timer, transition, stopping

  async function pause() {
    // A partially failed stop must be retried, even if maintenance ends meanwhile.
    enabled = null
    subscriptionService?.stopScheduler()
    const results = await Promise.allSettled([observationService.stop(), deviceService.stop(), entrySync?.stop()])
    const errors = results.filter(result => result.status === 'rejected').map(result => result.reason)
    if (errors.length) throw new AggregateError(errors, '暂停后台任务失败')
    enabled = false
  }

  async function reconcile() {
    const shouldRun = !inMaintenance()
    if (enabled === null) await pause()
    if (shouldRun === enabled) return
    if (!shouldRun) return pause()
    subscriptionService?.startScheduler()
    observationService.start()
    deviceService.start()
    entrySync?.start()
    enabled = true
  }

  function schedule() {
    if (stopping) return
    timer = setTimeout(() => {
      transition = reconcile().catch(() => console.error('后台维护状态切换失败')).finally(schedule)
    }, 500)
    timer.unref()
  }

  async function start() {
    await reconcile()
    roxyService?.resume().catch(() => {})
    schedule()
  }

  function stop() {
    if (stopping) return stopping
    clearTimeout(timer)
    stopping = (async () => {
      await transition
      try { await pause() }
      finally {
        try { await roxyService?.stop() }
        finally { await subscriptionService?.changeQueue }
      }
    })()
    return stopping
  }

  return { start, stop }
}
