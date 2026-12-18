import { randomBytes, scryptSync, timingSafeEqual } from 'node:crypto'
import path from 'node:path'
import { readJson, writeJson } from './server/updates/files.mjs'
import { createCredentialVersion, SessionStore } from './server/sessionStore.mjs'
import { SecretBox } from './server/subscriptions/crypto.mjs'

// Only cold imports with existing application credentials have a second login.
// New desktop profiles are scoped to the current Windows user by DPAPI.
export class DesktopAccount {
  constructor(directory,key) {
    this.file = path.join(directory,'account.json')
    this.sessions = path.join(directory,'sessions.sqlite')
    this.box = new SecretBox(key)
    this.attempts = 0
  }
  async save(data) { await writeJson(this.file,{protected:this.box.encrypt(JSON.stringify(data))}) }
  async authorize(input) {
    const saved = await readJson(this.file)
    if (!saved) return true
    const record = JSON.parse(this.box.decrypt(saved.protected))
    const {username,passwordHash,passwordSalt,version} = record
    this.env = {AUTH_USERNAME:username,AUTH_PASSWORD_SCRYPT:passwordHash,AUTH_PASSWORD_SALT:passwordSalt,AUTH_SESSION_VERSION:version}
    // A preflight returns only a readiness result and immediately shuts down.
    if (input.checking === true && input.verify === true && input.action === 'start') return true
    const store = new SessionStore({ filename:this.sessions, credentialVersion:createCredentialVersion(username,passwordHash,version),
      idleMs:7200000, absoluteMs:28800000 })
    try {
      if (record.token && store.find(record.token,{touch:true})) return true
      if (input.action !== 'login') return false
      if (++this.attempts > 8) throw Error('Too many attempts')
      const digest = scryptSync(String(input.password || ''),passwordSalt,64)
      if (!timingSafeEqual(digest,Buffer.from(passwordHash,'hex')) || username !== input.username) return false
      if (input.remember) {
        record.token = randomBytes(32).toString('base64url')
        store.create(record.token,username,Date.now(),{idleMs:2592000000,absoluteMs:2592000000})
        await this.save(record)
      }
      return true
    } finally { store.close() }
  }
  async forget(store) {
    const data = JSON.parse(this.box.decrypt((await readJson(this.file)).protected))
    if (data.token) store.delete(data.token)
    delete data.token
    await this.save(data)
  }
}
