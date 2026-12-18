// Build-time only. Reuse the deployment's read-only snapshot protocol inside
// Docker when the user explicitly requests rehearsal. Never require a host JS engine.
import {readFile,writeFile} from 'node:fs/promises'
import {join} from 'node:path'
import {buildOpenApi} from '../../../server/automation/contract.mjs'
const output=process.argv[2]
const api=buildOpenApi()
api.security=[{bearerAuth:[]}]
delete api.components.securitySchemes.browserSession
await writeFile(join(output,'openapi.json'),JSON.stringify(api))
const source=await readFile(new URL('../m2/migration.mjs',import.meta.url),'utf8')
const capture=source.slice(source.indexOf('async function capture('),source.indexOf('async function onlineCopy('))
if (!capture.startsWith('async function capture(')) throw Error('Check the migration helper')
const names=['subscriptions','sessions','audit','observability','api-tokens','proxy-sessions','browser-integrations']
const docs=['embedded-core.json','devices.json','entry-sync.json','entry-observations.json','ziyoumao-hosts.json']
await writeFile(join(output,'capture.txt'),'await ('+capture+')('+JSON.stringify(names)+','+JSON.stringify(docs)+')')
