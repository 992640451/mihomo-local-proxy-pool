import { build, preview } from 'vite'
import { fileURLToPath } from 'node:url'
const root = fileURLToPath(new URL('./', import.meta.url))
const config = { root, configFile: false, build: { outDir: '../.local/mark-preview', emptyOutDir: true } }
await build(config)
await preview({ ...config, preview: { host: '127.0.0.1', port: 4174, strictPort: true } })
