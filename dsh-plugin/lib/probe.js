export function be16(b, o) { return (b[o] << 8) | b[o + 1] }
export function be32(b, o) { return b[o] * 0x1000000 + ((b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]) }

function* boxes(buffer, start, end) {
  let pos = start
  while (pos + 8 <= end) {
    let size = be32(buffer, pos)
    const type = buffer.subarray(pos + 4, pos + 8).toString('latin1')
    let header = 8
    if (size === 1) {
      size = Number(buffer.readBigUInt64BE(pos + 8))
      header = 16
    } else if (size === 0) {
      size = end - pos
    }
    if (size < header || pos + size > end) return
    yield { type, start: pos + header, end: pos + size }
    pos += size
  }
}

function find(buffer, start, end, path) {
  let ranges = [{ start, end }]
  for (const name of path) {
    const next = []
    for (const range of ranges) {
      for (const box of boxes(buffer, range.start, range.end)) {
        if (box.type === name) next.push(box)
      }
    }
    if (next.length === 0) return []
    ranges = next
  }
  return ranges
}

function magicContainer(head) {
  if (head.length >= 4 && head[0] === 0x1a && head[1] === 0x45 && head[2] === 0xdf && head[3] === 0xa3) return 'matroska'
  if (head.length >= 12 && head.subarray(0, 4).toString('latin1') === 'RIFF' && head.subarray(8, 12).toString('latin1') === 'AVI ') return 'avi'
  if (head.length >= 4 && head[0] === 0x00 && head[1] === 0x00 && head[2] === 0x01 && head[3] === 0xba) return 'mpeg-ps'
  if (head.length >= 4 && head.subarray(0, 3).toString('latin1') === 'FLV') return 'flv'
  if (head.length >= 8 && head.readUInt32BE(0) === 0x3026b275 && head.readUInt32BE(4) === 0x8e66cf11) return 'asf'
  if (head.length >= 4 && head.subarray(0, 4).toString('latin1') === '.RMF') return 'realmedia'
  if (head.length >= 1 && head[0] === 0x47 && head.length > 188 && head[188] === 0x47) return 'mpeg-ts'
  return null
}

/**
 * Walk an MP4 box chain and return the end of its last valid box.
 * Discs authored with 32-bit sizes store 0x7FFFFFFF for anything above 2 GB;
 * the container itself still records the real length.
 */
export async function containerLength(read, limit) {
  let head
  try { head = await read(0, 16) } catch { return limit }
  if (head.length < 12 || head.subarray(4, 8).toString('latin1') !== 'ftyp') return limit
  let pos = 0
  for (let guard = 0; guard < 64 && pos + 8 <= limit; guard += 1) {
    const h = await read(pos, 16)
    if (h.length < 8) break
    let size = be32(h, 0)
    let header = 8
    if (size === 1) {
      if (h.length < 16) break
      size = Number(h.readBigUInt64BE(8))
      header = 16
    } else if (size === 0) {
      // Zero-size trailer after the last box is disc padding.
      break
    }
    if (size < header || pos + size > limit) break
    pos += size
  }
  return pos > 0 ? pos : limit
}

/**
 * Identify a media container and, for MP4, confirm the payload is a plain,
 * playable stream rather than encrypted bytes.
 *
 * The check reads the box chain, the sample tables, and the first video
 * sample's NAL length prefix. A valid prefix that exactly fills the declared
 * sample is strong evidence the mdat is not encrypted.
 */
export async function probeMedia(read, size) {
  if (!Number.isFinite(size) || size < 16) return { container: 'unknown' }
  const head = await read(0, Math.min(64, size))
  const container = magicContainer(head)

  if (head.length >= 12 && head.subarray(4, 8).toString('latin1') === 'ftyp') {
    return probeMp4(read, size)
  }
  return { container: container ?? 'unknown', plaintext: null, detail: container ? `recognized ${container} container` : 'unrecognized magic bytes' }
}

async function probeMp4(read, size) {
  const top = []
  let pos = 0
  while (pos + 8 <= size && top.length < 128) {
    const header = await read(pos, Math.min(32, size - pos))
    if (header.length < 8) break
    let boxSize = be32(header, 0)
    const type = header.subarray(4, 8).toString('latin1')
    let boxHeader = 8
    if (boxSize === 1) {
      if (header.length < 16) break
      boxSize = Number(header.readBigUInt64BE(8))
      boxHeader = 16
    } else if (boxSize === 0) {
      boxSize = size - pos
    }
    if (boxSize < boxHeader || pos + boxSize > size) break
    top.push({ type, pos, size: boxSize, header: boxHeader })
    pos += boxSize
  }

  const moovBox = top.find((box) => box.type === 'moov')
  const mdatBox = top.find((box) => box.type === 'mdat')
  const result = {
    container: 'mp4',
    hasMoov: Boolean(moovBox),
    hasMdat: Boolean(mdatBox),
    mdatToEof: Boolean(mdatBox && mdatBox.pos + mdatBox.size === size),
    durationSec: null,
    width: null,
    height: null,
    codec: null,
    audioCodec: null,
    plaintext: null,
    detail: '',
  }
  if (!moovBox || !mdatBox) {
    result.plaintext = false
    result.detail = 'missing moov or mdat box'
    return result
  }
  if (moovBox.size > 16 * 1024 * 1024) {
    result.detail = 'moov box too large to inspect'
    return result
  }

  const moov = await read(moovBox.pos + moovBox.header, moovBox.size - moovBox.header)
  const movieHeader = find(moov, 0, moov.length, ['mvhd'])[0]
  if (movieHeader) {
    const version = moov[movieHeader.start]
    if (version === 1) {
      const timescale = be32(moov, movieHeader.start + 20)
      const duration = Number(moov.readBigUInt64BE(movieHeader.start + 24))
      if (timescale > 0) result.durationSec = duration / timescale
    } else {
      const timescale = be32(moov, movieHeader.start + 12)
      const duration = be32(moov, movieHeader.start + 16)
      if (timescale > 0) result.durationSec = duration / timescale
    }
  }

  for (const track of find(moov, 0, moov.length, ['trak'])) {
    const handler = find(moov, track.start, track.end, ['mdia', 'hdlr'])[0]
    const kind = handler ? moov.subarray(handler.start + 8, handler.start + 12).toString('latin1') : ''
    const stsd = find(moov, track.start, track.end, ['mdia', 'minf', 'stbl', 'stsd'])[0]
    if (!stsd) continue
    const format = moov.subarray(stsd.start + 12, stsd.start + 16).toString('latin1')
    if (kind === 'vide' && result.codec === null) {
      result.codec = format
      result.width = be16(moov, stsd.start + 40)
      result.height = be16(moov, stsd.start + 42)
    } else if (kind === 'soun' && result.audioCodec === null) {
      result.audioCodec = format
    }
  }

  // First video sample: a valid NAL length prefix proves the mdat is plaintext.
  for (const track of find(moov, 0, moov.length, ['trak'])) {
    const handler = find(moov, track.start, track.end, ['mdia', 'hdlr'])[0]
    const kind = handler ? moov.subarray(handler.start + 8, handler.start + 12).toString('latin1') : ''
    if (kind !== 'vide') continue
    const stsz = find(moov, track.start, track.end, ['mdia', 'minf', 'stbl', 'stsz'])[0]
    const stco = find(moov, track.start, track.end, ['mdia', 'minf', 'stbl', 'stco'])[0]
    if (!stsz || !stco) break
    const count = be32(moov, stsz.start + 8)
    const firstSize = be32(moov, stsz.start + 12)
    const firstOffset = be32(moov, stco.start + 8)
    if (count > 0 && firstSize >= 5 && firstOffset + firstSize <= size) {
      const probeLength = Math.min(firstSize, 1024 * 1024)
      const sample = await read(firstOffset, probeLength)
      let pos = 0
      let nals = 0
      let valid = true
      while (pos + 5 <= sample.length) {
        const nalLength = be32(sample, pos)
        if (nalLength < 1 || pos + 4 + nalLength > firstSize) { valid = false; break }
        const type = sample[pos + 4] & 0x1f
        if (type <= 0 || type >= 24) { valid = false; break }
        pos += 4 + nalLength
        nals += 1
        if (nals > 64) break
      }
      const exact = firstSize <= probeLength
      result.plaintext = valid && nals > 0 && (!exact || pos === firstSize)
    }
    break
  }

  result.detail = `MP4 ${result.codec ?? '?'}/${result.audioCodec ?? '?'} ${result.width ?? '?'}x${result.height ?? '?'}`
  return result
}
