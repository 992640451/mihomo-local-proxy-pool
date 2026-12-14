import { Resolver } from 'node:dns/promises'
import { isIPv4 } from 'node:net'
import YAML from 'yaml'
import { blockedIpv4 } from './fetcher.mjs'

function hostname(value) {
  const name = String(value || '').toLowerCase().replace(/\.$/, '')
  return name.length <= 253 && name.includes('.') && !isIPv4(name)
    && name.split('.').every(label => /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(label))
    ? name : ''
}

// Match locally so a provider cannot install wildcard rules for unrelated traffic.
function matchPolicy(policy, host) {
  if (Object.hasOwn(policy, host)) return policy[host]
  for (let suffix = host; suffix.includes('.'); suffix = suffix.slice(suffix.indexOf('.') + 1)) {
    if (Object.hasOwn(policy, '+.' + suffix)) return policy['+.' + suffix]
    if (suffix === host.slice(host.indexOf('.') + 1) && Object.hasOwn(policy, '*.' + suffix)) return policy['*.' + suffix]
  }
}

async function tcpEndpoint(value, resolve) {
  if (typeof value !== 'string') return
  const match = /^tcp:\/\/([a-z0-9.-]+)(?::(\d{1,5}))?$/i.exec(value)
  if (!match) return
  const [, server, port = '53'] = match
  if (Number(port) < 1 || Number(port) > 65535) return
  const ips = isIPv4(server) ? [server] : hostname(server) ? await resolve(server) : []
  // Pin the checked address. Never pass resolver options or private targets to the core.
  const ip = ips.find(address => isIPv4(address) && !blockedIpv4(address))
  if (ip) return 'tcp://' + ip + ':' + Number(port)
}

export async function subscriptionDns(snapshots, definitions, proxies, resolver = new Resolver({ timeout: 1500, tries: 1 })) {
  const policies = new Map()
  for (const { id, content } of snapshots) {
    try {
      const dns = YAML.parse(content)?.dns
      if (dns?.enable === true && dns['nameserver-policy']) policies.set(id, dns['nameserver-policy'])
    } catch {
      // Legacy snapshots may contain a non-YAML source. Never log subscription contents.
    }
  }
  if (!policies.size) return
  const owners = new Map()
  for (const { id, providerId, raw } of definitions) {
    if (!proxies.has('ppm-node-' + id)) continue
    const host = hostname(raw.server)
    if (!host) continue
    // Mihomo has one global policy map. Shared hosts must keep system resolution.
    if (owners.has(host) && owners.get(host) !== providerId) owners.set(host, null)
    else owners.set(host, providerId)
  }
  const lookups = new Map()
  function resolve(server) {
    if (!lookups.has(server)) {
      if (lookups.size >= 32) return []
      lookups.set(server, resolver.resolve4(server).catch(() => []))
    }
    return lookups.get(server)
  }
  const rules = {}
  await Promise.all([...owners].map(async ([host, id]) => {
    const policy = policies.get(id)
    if (!policy) return
    const value = matchPolicy(policy, host)
    const endpoints = Array.isArray(value) ? value.slice(0, 4) : [value]
    const resolved = await Promise.all(endpoints.map(item => tcpEndpoint(item, resolve)))
    const valid = resolved.filter(Boolean)
    if (valid.length) rules[host] = valid
  }))
  if (Object.keys(rules).length) return { enable: true, ipv6: true, nameserver: ['system'], 'nameserver-policy': rules }
}
