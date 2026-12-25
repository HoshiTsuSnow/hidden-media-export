import fsp from 'node:fs/promises'
import path from 'node:path'
import { createHash } from 'node:crypto'

const COPY_CHUNK = 4 * 1024 * 1024
const WINDOWS_RESERVED = new Set([
  'con', 'prn', 'aux', 'nul',
  'com1', 'com2', 'com3', 'com4', 'com5', 'com6', 'com7', 'com8', 'com9',
  'lpt1', 'lpt2', 'lpt3', 'lpt4', 'lpt5', 'lpt6', 'lpt7', 'lpt8', 'lpt9',
])

export function sanitizeSegment(segment) {
  let value = String(segment)
    .replace(/[<>:"/\\|?*\u0000-\u001f]/gu, '_')
    // A GBK name truncated mid-character decodes to U+FFFD; drop the shard.
    .replace(/\uFFFD+/gu, '')
    .replace(/[\s.]+$/u, '')
    .trim()
  if (value === '') value = 'unnamed'
  if (WINDOWS_RESERVED.has(value.toLowerCase())) value = `_${value}`
  if (value.length > 96) value = value.slice(0, 96)
  return value
}

function splitName(name) {
  const dot = name.lastIndexOf('.')
  if (dot <= 0 || dot === name.length - 1) return { base: name, ext: '' }
  return { base: name.slice(0, dot), ext: name.slice(dot) }
}

async function exists(target) {
  try { await fsp.access(target); return true } catch { return false }
}

async function pickName(dir, name, used, overwrite) {
  const key = (candidate) => `${dir.toLowerCase()}|${candidate.toLowerCase()}`
  const { base, ext } = splitName(sanitizeSegment(name))
  let candidate = `${base}${ext}`
  if (overwrite && !used.has(key(candidate))) {
    used.set(key(candidate), candidate)
    return candidate
  }
  let index = 2
  while (used.has(key(candidate)) || (await exists(path.join(dir, candidate)))) {
    candidate = `${base} (${index})${ext}`
    index += 1
  }
  used.set(key(candidate), candidate)
  return candidate
}

export function formatBytes(bytes) {
  if (!Number.isFinite(bytes)) return '?'
  const units = ['B', 'KiB', 'MiB', 'GiB', 'TiB']
  let value = bytes
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) { value /= 1024; unit += 1 }
  return `${value >= 100 || unit === 0 ? Math.round(value) : value.toFixed(1)} ${units[unit]}`
}

/**
 * Copy one candidate's extent range out of the source into `outputDir`.
 *
 * Data goes to a `.part` file that is renamed into place only after the last
 * byte is written, so a read error, full disk, or cancellation never leaves a
 * truncated file that looks like a finished video. Reads are chunked and await
 * between chunks so a long export does not block the Harness event loop.
 */
export async function exportOne({ source, item, blockSize, outputDir, used, overwrite, signal }) {
  await fsp.mkdir(outputDir, { recursive: true })
  const fileName = await pickName(outputDir, item.name, used, overwrite)
  const dest = path.join(outputDir, fileName)
  const part = `${dest}.part`
  const handle = await fsp.open(part, 'w')
  const hash = createHash('md5')
  let written = 0
  let offsetInFile = 0
  let closed = false
  try {
    while (written < item.size) {
      if (signal?.aborted) throw new Error('export cancelled')
      const length = Math.min(COPY_CHUNK, item.size - written)
      const chunk = await source.readAt(item.extent * blockSize + offsetInFile, length)
      await handle.write(chunk, 0, chunk.length)
      hash.update(chunk)
      written += chunk.length
      offsetInFile += chunk.length
    }
    await handle.close()
    closed = true
    await fsp.rename(part, dest)
  } catch (error) {
    if (!closed) await handle.close().catch(() => {})
    await fsp.unlink(part).catch(() => {})
    throw error
  }
  return { dest, fileName, bytes: written, md5: hash.digest('hex') }
}

export async function readLocal(target) {
  const handle = await fsp.open(target, 'r')
  const st = await handle.stat()
  return {
    size: st.size,
    async read(offset, length) {
      const buffer = Buffer.allocUnsafe(length)
      const { bytesRead } = await handle.read(buffer, 0, length, offset)
      return buffer.subarray(0, bytesRead)
    },
    close: () => handle.close(),
  }
}
