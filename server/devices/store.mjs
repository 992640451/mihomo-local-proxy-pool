import { mkdir, readFile, rename, writeFile } from 'node:fs/promises'
import path from 'node:path'
import { randomUUID } from 'node:crypto'

export class DeviceStore {
  constructor(filename) { this.filename = filename; this.bindings = {} }
  async initialize() {
    try {
      const state = JSON.parse(await readFile(this.filename, 'utf8'))
      if (state.version !== 1 || !state.bindings || typeof state.bindings !== 'object' || Array.isArray(state.bindings)) throw new Error('不支持的设备配置版本')
      this.bindings = state.bindings
    } catch (error) { if (error.code !== 'ENOENT') throw error }
  }
  async save() {
    await mkdir(path.dirname(this.filename), { recursive: true })
    const temporary = `${this.filename}.${randomUUID()}.tmp`
    await writeFile(temporary, JSON.stringify({ version: 1, bindings: this.bindings }, null, 2), { mode: 0o600 })
    await rename(temporary, this.filename)
  }
}
