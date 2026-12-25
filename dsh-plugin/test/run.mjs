import { apply } from '../index.js'
import path from 'node:path'
import fsp from 'node:fs/promises'
import { fileURLToPath } from 'node:url'

const here = path.dirname(fileURLToPath(import.meta.url))
const iso = path.join(here, 'test-hidden.iso')
const outDir = path.join(here, 'out')

let tool
apply({ tools: { register(definition) { tool = definition } } }, {})

const signal = new AbortController().signal
const scan = await tool.execute({ target: iso, mode: 'scan' }, { signal })
console.log('=== SCAN ===')
console.log(JSON.stringify(scan, null, 2))

await fsp.rm(outDir, { recursive: true, force: true })
const exported = await tool.execute({ target: iso, outputDir: outDir, probe: true }, { signal })
console.log('=== EXPORT ===')
console.log(JSON.stringify(exported, null, 2))

console.log('=== FILES ===')
for (const entry of exported.exported) {
  const st = await fsp.stat(entry.file)
  console.log(path.basename(entry.file), st.size, 'md5', entry.md5, 'plaintext', entry.plaintext, 'dims', `${entry.width}x${entry.height}`, entry.codec)
}
