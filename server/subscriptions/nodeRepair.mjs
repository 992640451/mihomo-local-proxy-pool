import { createHash } from 'node:crypto'

const nameOf = node => String(node?.raw?.name || '').trim()
const keyOf = node => JSON.stringify([node.providerId, nameOf(node)])

// Index once per catalog read. Only subscription IDs identify the original
// source: different providers may have the same display name and node names.
export function createNodeRepairPlanner(byId) {
  const candidates = new Map()
  for (const node of byId.values()) {
    if (!node.providerId || !nameOf(node) || !node.active || !node.subscriptionEnabled) continue
    const key = keyOf(node)
    if (!candidates.has(key)) candidates.set(key, [])
    candidates.get(key).push(node.id)
  }

  return port => {
    const entries = []
    const targets = new Map()
    for (const id of port.nodeIds) {
      const old = byId.get(id)
      if (old && old.active !== false && old.subscriptionEnabled !== false) continue
      const entry = { id, name: nameOf(old), provider: old?.provider }
      entries.push(entry)
      if (!old?.providerId || !entry.name) entry.reason = '缺少原节点信息'
      else if (!old.subscriptionEnabled) entry.reason = '原订阅已停用'
      else {
        const ids = candidates.get(keyOf(old)) || []
        if (!ids.length) entry.reason = '原订阅中没有同名节点'
        else if (ids.length > 1) entry.reason = '原订阅中有多个同名节点'
        else if (port.nodeIds.includes(ids[0])) entry.reason = '同名节点已在代理池中'
        else {
          entry.replacementId = ids[0]
          targets.set(ids[0], (targets.get(ids[0]) || 0) + 1)
        }
      }
    }
    if (!entries.length) return null
    // Do not collapse two former pool positions into a single target.
    for (const entry of entries) {
      if (targets.get(entry.replacementId) > 1) {
        delete entry.replacementId
        entry.reason = '多个失效节点匹配到同一节点'
      }
    }
    const count = entries.filter(entry => entry.replacementId).length
    const revision = createHash('sha256').update(JSON.stringify([port, entries])).digest('hex')
    return { entries, count, revision }
  }
}
