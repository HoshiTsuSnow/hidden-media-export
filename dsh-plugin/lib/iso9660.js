export const SECTOR = 2048

export function le16(b, o) { return b[o] | (b[o + 1] << 8) }
export function le32(b, o) { return (b[o] | (b[o + 1] << 8) | (b[o + 2] << 16)) + b[o + 3] * 0x1000000 }
export function be32(b, o) { return b[o] * 0x1000000 + ((b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]) }

let gbkDecoder = null
function decodeGbk(bytes) {
  if (gbkDecoder === null) {
    try { gbkDecoder = new TextDecoder('gbk') } catch { gbkDecoder = false }
  }
  if (gbkDecoder) return gbkDecoder.decode(bytes)
  return Buffer.from(bytes).toString('latin1')
}

function ascii(bytes) {
  let out = ''
  for (const byte of bytes) out += byte >= 0x20 && byte < 0x7f ? String.fromCharCode(byte) : byte === 0 ? '' : '\uFFFD'
  return out
}

function trimVolumeId(bytes) {
  const end = bytes.indexOf(0)
  const slice = end === -1 ? bytes : bytes.subarray(0, end)
  let text = slice.some((b) => b >= 0x80) ? decodeGbk(slice) : ascii(slice)
  return text.replace(/[\s\u0000]+$/u, '').trim()
}

function parseDirRecord(buffer, offset, decodeName) {
  const length = buffer[offset]
  if (length < 34) return null
  const extent = le32(buffer, offset + 2)
  const size = le32(buffer, offset + 10)
  const flags = buffer[offset + 25]
  const nameLength = buffer[offset + 32]
  if (offset + 33 + nameLength > buffer.length) return null
  const raw = buffer.subarray(offset + 33, offset + 33 + nameLength)
  const self = nameLength === 1 && (raw[0] === 0 || raw[0] === 1)
  let name = self ? '' : decodeName(raw)
  if (!self) name = name.replace(/;1$/u, '')
  return {
    length, extent, size, flags, raw,
    isDir: (flags & 0x02) !== 0,
    hidden: (flags & 0x01) !== 0,
    associated: (flags & 0x04) !== 0,
    multiExtent: (flags & 0x80) !== 0,
    self, name,
  }
}

/**
 * Detect a directory whose record was disguised as a small file: the
 * directory bit is cleared, so normal readers never descend into it, but the
 * extent still opens with a valid self record.
 */
async function looksLikeDirectory(source, blockSize, extent, declaredSize) {
  if (declaredSize <= 0 || declaredSize > 65536) return 0
  let head
  try { head = await source.readAt(extent * blockSize, SECTOR) } catch { return 0 }
  if (head.length < 34) return 0
  const length = head[0]
  if (length < 34 || length > SECTOR) return 0
  if ((head[25] & 0x02) === 0) return 0
  if (le32(head, 2) !== extent) return 0
  if (head[32] !== 1 || (head[33] !== 0 && head[33] !== 1)) return 0
  const size = le32(head, 10)
  if (size <= 0 || size > 1024 * 1024) return 0
  return size
}

async function walkTree(source, blockSize, root, decodeName, limitEntries) {
  const entries = []
  const stack = [{ extent: root.extent, size: root.size, prefix: '' }]
  const seenDirs = new Set()
  while (stack.length > 0) {
    const dir = stack.pop()
    const key = `${dir.extent}:${dir.size}`
    if (seenDirs.has(key)) continue
    seenDirs.add(key)
    const data = await source.readAt(dir.extent * blockSize, dir.size)
    let offset = 0
    while (offset < data.length) {
      const length = data[offset]
      if (length === 0) {
        offset = (Math.floor(offset / SECTOR) + 1) * SECTOR
        continue
      }
      if (offset + length > data.length) break
      const record = parseDirRecord(data, offset, decodeName)
      offset += length
      if (!record || record.self) continue
      const fullPath = dir.prefix === '' ? record.name : `${dir.prefix}/${record.name}`
      const entry = {
        path: fullPath,
        name: record.name,
        extent: record.extent,
        size: record.size,
        flags: record.flags,
        isDir: record.isDir,
        hidden: record.hidden,
        associated: record.associated,
        multiExtent: record.multiExtent,
      }
      entries.push(entry)
      if (entries.length > limitEntries) {
        throw new Error(`directory tree exceeds ${limitEntries} entries; refusing to continue`)
      }
      let descend = record.isDir
      let childSize = record.size
      if (!descend) {
        const disguised = await looksLikeDirectory(source, blockSize, record.extent, record.size)
        if (disguised > 0) {
          descend = true
          childSize = disguised
          entry.isDir = true
        }
      }
      if (descend && fullPath !== '') {
        stack.push({ extent: record.extent, size: childSize, prefix: fullPath })
      }
    }
  }
  return entries
}

/**
 * Read the ISO 9660 volume descriptors and both directory trees.
 *
 * The primary tree is authoritative for on-disc data; the Joliet tree is what
 * Windows Explorer normally renders. A file present in the primary tree but
 * absent from (or stubbed in) the Joliet tree is exactly the hiding pattern
 * this plugin targets.
 */
export async function readVolume(source, { limitEntries = 200000 } = {}) {
  const descriptors = await source.readAt(16 * SECTOR, 16 * SECTOR)
  let pvd = null
  let svd = null
  for (let index = 0; index < 16; index += 1) {
    const offset = index * SECTOR
    if (descriptors.subarray(offset + 1, offset + 6).toString('latin1') !== 'CD001') continue
    const type = descriptors[offset]
    if (type === 1 && !pvd) pvd = offset
    if (type === 2 && !svd) {
      const escape = descriptors.subarray(offset + 88, offset + 91)
      if (escape[0] === 0x25 && escape[1] === 0x2f) svd = offset
    }
    if (type === 255) break
  }
  if (pvd === null) {
    throw new Error('第 16 扇区没有 ISO 9660 主卷描述符：这可能是 UDF 光盘、音频 CD 或空盘，暂不支持')
  }

  const blockSize = le16(descriptors, pvd + 128) || SECTOR
  const volumeSpaceSize = le32(descriptors, pvd + 80)
  const volumeId = trimVolumeId(descriptors.subarray(pvd + 40, pvd + 72))
  const systemId = trimVolumeId(descriptors.subarray(pvd + 8, pvd + 40))
  const primaryRoot = parseDirRecord(descriptors, pvd + 156, (raw) => (raw.some((b) => b >= 0x80) ? decodeGbk(raw) : ascii(raw)))
  if (!primaryRoot) throw new Error('主卷描述符损坏：缺少根目录记录')

  const primaryEntries = await walkTree(source, blockSize, { extent: primaryRoot.extent, size: primaryRoot.size }, (raw) => (raw.some((b) => b >= 0x80) ? decodeGbk(raw) : ascii(raw)), limitEntries)

  let joliet = null
  if (svd !== null) {
    const jolietRoot = parseDirRecord(descriptors, svd + 156, (raw) => new TextDecoder('utf-16be').decode(raw))
    if (jolietRoot) {
      const entries = await walkTree(source, blockSize, { extent: jolietRoot.extent, size: jolietRoot.size }, (raw) => new TextDecoder('utf-16be').decode(raw), limitEntries)
      joliet = {
        root: { extent: jolietRoot.extent, size: jolietRoot.size },
        entries,
      }
    }
  }

  const bytes = volumeSpaceSize * blockSize
  if (source.size() == null && bytes > 0) source.setSize(bytes)

  return {
    blockSize,
    volumeSpaceSize,
    volumeId,
    systemId,
    bytes,
    primary: { root: { extent: primaryRoot.extent, size: primaryRoot.size }, entries: primaryEntries },
    joliet,
  }
}
