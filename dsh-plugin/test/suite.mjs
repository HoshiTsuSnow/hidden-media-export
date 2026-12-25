import { pathToFileURL } from 'node:url'
import path from 'node:path'
import fsp from 'node:fs/promises'
import { fileURLToPath } from 'node:url'

const here = path.dirname(fileURLToPath(import.meta.url))
const pkg = path.join(here, '..')
const tools = await import(pathToFileURL(process.env.DSH_INSTALL_DIR.replace(/\\/g, '/') + '/../dsh-tools/lib/index.js').href)
const plugin = await import(pathToFileURL(path.join(pkg, 'index.js')).href)
const { exportOne } = await import(pathToFileURL(path.join(pkg, 'lib/export.js')).href)
const { normalizeTarget } = await import(pathToFileURL(path.join(pkg, 'lib/source.js')).href)

let failures = 0
function check(label, condition, detail = '') {
  console.log(`${condition ? 'PASS' : 'FAIL'} ${label}${detail ? ` — ${detail}` : ''}`)
  if (!condition) failures += 1
}

let def
plugin.apply({ tools: { register(d) { def = d } } }, {})
check('tool registered', def?.name === 'export_hidden_media')
check('parameters schema valid', tools.validateJsonSchemaValue(def.parameters, { target: 'E:' }, 'args').length === 0)
check('bad args rejected', tools.validateJsonSchemaValue(def.parameters, { target: 5 }, 'args').length > 0)

// target resolution
check('bare letter', (await normalizeTarget('E')).kind === 'device')
check('drive root E:', (await normalizeTarget('E:')).kind === 'device')
check('drive root E:\\', (await normalizeTarget('E:\\')).kind === 'device')
const iso = path.join(here, 'test-hidden.iso')
check('iso path', (await normalizeTarget(iso)).kind === 'image')
let missing = null
try { await normalizeTarget('C:\\definitely-missing.iso') } catch (e) { missing = e.message }
check('missing iso rejected', missing?.includes('找不到镜像文件'), missing)

// scan + export
const out = path.join(here, 'out-suite')
await fsp.rm(out, { recursive: true, force: true })
const signal = new AbortController().signal
const scan = await def.execute({ target: iso, mode: 'scan' }, { signal })
check('scan finds 2 hidden', scan.counts.hidden === 2 && scan.counts.visible === 1, JSON.stringify(scan.counts))
check('scan exported none', scan.counts.exported === 0 && !scan.manifest)

const exported = await def.execute({ target: iso, outputDir: out }, { signal })
check('export 2 files', exported.counts.exported === 2, JSON.stringify(exported.counts))
check('output validated', tools.validateJsonSchemaValue(def.output.schema, exported, 'value').length === 0)
check('plaintext detected', exported.exported.some((e) => e.plaintext === true))
check('no .part leftovers', (await fsp.readdir(out)).every((f) => !f.endsWith('.part')))
check('manifest written', (await fsp.readdir(out)).includes('export-manifest.json'))

const again = await def.execute({ target: iso, outputDir: out }, { signal })
check('duplicate names get suffix', again.exported.every((e) => /\(\d+\)/.test(e.file)), again.exported.map((e) => path.basename(e.file)).join(','))

const vis = await def.execute({ target: iso, outputDir: out, includeVisible: true }, { signal })
check('includeVisible exports 3', vis.counts.exported === 3, JSON.stringify(vis.counts))

// cancellation
const aborted = new AbortController()
aborted.abort()
const cancelOut = path.join(here, 'out-cancel')
await fsp.rm(cancelOut, { recursive: true, force: true })
const cancelled = await def.execute({ target: iso, outputDir: cancelOut }, { signal: aborted.signal })
check('cancelled returns warning', cancelled.warnings.some((w) => w.includes('取消')), cancelled.warnings.join('|'))

// failure cleanup: source throws mid-read
const failDir = path.join(here, 'out-fail')
await fsp.rm(failDir, { recursive: true, force: true })
const failingSource = {
  readAt: async () => { throw new Error('simulated read failure') },
}
let threw = null
try {
  await exportOne({ source: failingSource, item: { name: 'x.mp4', extent: 0, size: 1024 * 1024 }, blockSize: 2048, outputDir: failDir, used: new Map(), overwrite: false, signal: new AbortController().signal })
} catch (e) { threw = e.message }
const leftovers = await fsp.readdir(failDir).catch(() => [])
check('failed export throws', threw?.includes('simulated'), threw)
check('failed export leaves no file', leftovers.length === 0, leftovers.join(','))

for (const dir of ['out-suite', 'out-cancel', 'out-fail']) await fsp.rm(path.join(here, dir), { recursive: true, force: true })
console.log(failures === 0 ? 'ALL TESTS PASSED' : `${failures} TEST(S) FAILED`)
process.exitCode = failures === 0 ? 0 : 1
