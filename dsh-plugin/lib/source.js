import fsp from 'node:fs/promises'
import path from 'node:path'

export const SECTOR = 2048
const IMAGE_EXTENSIONS = new Set(['.iso', '.img', '.bin', '.nrg', '.mdf', '.udf'])

function deviceFor(letter) {
  const drive = `${letter.toUpperCase()}:`
  return {
    kind: 'device',
    path: process.platform === 'win32' ? `\\\\.\\${drive}` : drive,
    display: `${drive}\\`,
  }
}

function looksLikeImage(target) {
  return IMAGE_EXTENSIONS.has(path.extname(target).toLowerCase())
}

/**
 * Resolve a user target to a disk image or a raw optical device.
 *
 * Accepts a drive letter ("E"), a drive root ("E:" or "E:\"), a folder on the
 * mounted disc ("E:\VIDEOS" — the drive letter is used instead), or an image
 * file. A missing `.iso` never falls back to a drive, so a typo cannot read the
 * wrong device.
 */
export async function normalizeTarget(target) {
  const raw = String(target ?? '').trim()
  if (raw === '') throw new Error('缺少 target：请传盘符（如 "E:"）、光盘上的文件夹，或 .iso 镜像路径')

  if (process.platform === 'win32') {
    if (/^[A-Za-z]$/u.test(raw)) return deviceFor(raw)
    const root = /^([A-Za-z]):[\\/]?$/u.exec(raw)
    if (root) return deviceFor(root[1])
  }

  const resolved = path.resolve(raw)
  let stats = null
  try { stats = await fsp.stat(resolved) } catch { stats = null }

  if (stats?.isFile()) return { kind: 'image', path: resolved, display: resolved }
  if (stats?.isDirectory()) {
    const mounted = /^([A-Za-z]):[\\/]/u.exec(resolved)
    if (process.platform === 'win32' && mounted) {
      return deviceFor(mounted[1])
    }
    throw new Error(`"${raw}" 是文件夹；请改传盘符（如 "E:"）或 .iso 镜像路径`)
  }

  if (looksLikeImage(raw)) {
    throw new Error(`找不到镜像文件 "${raw}"`)
  }
  if (process.platform === 'win32') {
    const loose = /^([A-Za-z]):/u.exec(raw)
    if (loose) return deviceFor(loose[1])
  }
  throw new Error(`无法打开 "${raw}"：既不是可读的镜像文件，也不是光驱盘符`)
}

/**
 * Open a target and expose aligned positional reads.
 *
 * Raw optical devices on Windows reject unaligned offsets and lengths, so every
 * read is widened to whole 2048-byte sectors and then sliced back down.
 */
export async function openSource(target) {
  const norm = await normalizeTarget(target)
  let handle
  if (norm.kind === 'image') {
    try {
      handle = await fsp.open(norm.path, 'r')
    } catch (error) {
      throw new Error(`无法打开镜像 "${norm.path}"：${error.message}`)
    }
    return makeSource({ ...norm, handle, size: (await handle.stat()).size })
  }

  try {
    handle = await fsp.open(norm.path, 'r')
  } catch (error) {
    const hint = process.platform === 'win32'
      ? '若目标是原始光驱，请以管理员身份运行 DSH 后重试。'
      : ''
    throw new Error(`无法打开设备 "${norm.path}"：${error.message}。${hint}`)
  }
  return makeSource({ ...norm, handle, size: null })
}

function makeSource({ kind, path: filePath, display, handle, size }) {
  let total = size

  async function readAt(offset, length) {
    if (!Number.isFinite(offset) || offset < 0) throw new Error(`无效偏移 ${offset}`)
    if (!Number.isFinite(length) || length < 0) throw new Error(`无效长度 ${length}`)
    if (length === 0) return Buffer.alloc(0)
    const start = offset - (offset % SECTOR)
    const skip = offset - start
    const need = skip + length
    const sectors = Math.ceil(need / SECTOR)
    const buffer = Buffer.allocUnsafe(sectors * SECTOR)
    let filled = 0
    while (filled < buffer.length) {
      const { bytesRead } = await handle.read(buffer, filled, buffer.length - filled, start + filled)
      if (bytesRead <= 0) break
      filled += bytesRead
    }
    if (filled < need) {
      throw new Error(`读取字节 ${offset} 时数据不足（需要 ${length}，实际 ${Math.max(0, filled - skip)}）；光盘可能已被弹出`)
    }
    return buffer.subarray(skip, skip + length)
  }

  async function stat() {
    if (total == null) {
      try { total = (await handle.stat()).size } catch { total = 0 }
    }
    return total
  }

  return {
    kind,
    path: filePath,
    display,
    readAt,
    size: () => (total == null ? null : total),
    setSize(value) { total = value },
    async close() {
      try { await handle.close() } catch { /* already closed */ }
    },
  }
}
