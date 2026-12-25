import os from 'node:os'
import path from 'node:path'
import fsp from 'node:fs/promises'

import { openSource } from './lib/source.js'
import { readVolume } from './lib/iso9660.js'
import { DEFAULT_MEDIA_EXTENSIONS, classify } from './lib/detect.js'
import { exportOne, formatBytes, readLocal, sanitizeSegment } from './lib/export.js'
import { containerLength, probeMedia } from './lib/probe.js'

export const inject = ['tools']

const REASON_TEXT = {
  'not-in-joliet': '不在 Joliet 目录视图中',
  'joliet-stub': 'Joliet 中只是小尺寸假条目',
  'hidden-flag': '目录记录带隐藏标志',
  'joliet-hidden-only': '仅在 Joliet 树中被隐藏',
  'multi-extent-unsupported': '多区段文件，暂不支持',
  'no-joliet': '卷无 Joliet 树',
}

const LIST_LIMIT = 12

function defaultOutputDir(config, label) {
  if (config && typeof config.defaultOutputDir === 'string' && config.defaultOutputDir.trim() !== '') {
    return config.defaultOutputDir.trim()
  }
  const disc = sanitizeSegment(label && label.trim() !== '' ? label.trim() : 'disc')
  return path.join(os.homedir(), 'Videos', 'HiddenMediaExport', disc)
}

function resolveOutputDir(input, config, label) {
  let dir = input.outputDir && String(input.outputDir).trim() !== ''
    ? String(input.outputDir).trim()
    : defaultOutputDir(config, label)
  if (dir === '~' || dir.startsWith('~/') || dir.startsWith('~\\')) dir = path.join(os.homedir(), dir.slice(1))
  if (!path.isAbsolute(dir)) dir = path.join(os.homedir(), dir)
  return path.resolve(dir)
}

function workspaceDir(exec) {
  try {
    const cwd = exec?.agent?.session?.header?.cwd
    if (typeof cwd === 'string' && path.isAbsolute(cwd)) return cwd
  } catch { /* fall through */ }
  return process.cwd()
}

/**
 * Pick a directory the Host can actually write to.
 *
 * The default lives under the user's Videos folder, but a sandboxed Host may
 * only write inside the session workspace; in that case fall back there and say
 * so instead of failing the whole export.
 */
async function prepareOutputDir({ preferred, explicit, volumeId, exec, warnings }) {
  try {
    await fsp.mkdir(preferred, { recursive: true })
    return preferred
  } catch (error) {
    if (explicit) {
      throw new Error(`无法创建导出目录 ${preferred}：${error.message}。请把 outputDir 改成有写权限的目录（通常位于当前工作区内）。`)
    }
    const fallback = path.join(workspaceDir(exec), 'HiddenMediaExport', sanitizeSegment(volumeId && volumeId.trim() !== '' ? volumeId.trim() : 'disc'))
    try {
      await fsp.mkdir(fallback, { recursive: true })
    } catch (second) {
      throw new Error(`默认导出目录不可写（${error.message}），工作区回退目录也不可写（${second.message}）。请用 outputDir 指定可写目录。`)
    }
    warnings.push(`默认目录 ${preferred} 不可写（文件沙箱限制），已改用工作区目录 ${fallback}`)
    return fallback
  }
}

function seconds(value) {
  if (!Number.isFinite(value)) return undefined
  const total = Math.round(value)
  const h = Math.floor(total / 3600)
  const m = Math.floor((total % 3600) / 60)
  const s = total % 60
  return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}` : `${m}:${String(s).padStart(2, '0')}`
}

function describeMedia(item) {
  const details = []
  if (item.durationSec) details.push(seconds(item.durationSec))
  if (item.width && item.height) details.push(`${item.width}x${item.height}`)
  if (item.codec) details.push(item.codec)
  if (item.plaintext === true) details.push('明文可播')
  if (item.plaintext === false) details.push('码流异常')
  return details.length > 0 ? ` [${details.join(', ')}]` : ''
}

function renderText(args, value) {
  const lines = []
  const volume = value.volume
  lines.push(`目标 ${value.target} — ${volume.label || '无卷标'}，${volume.system || 'ISO 9660'}，${formatBytes(volume.bytes)}${volume.joliet ? '，含 Joliet' : '，无 Joliet'}`)
  lines.push(`媒体文件 ${value.counts.media} 个：隐藏 ${value.counts.hidden}，正常可见 ${value.counts.visible}，已导出 ${value.counts.exported}`)
  if (value.exported.length === 0 && !value.manifest) lines.push('（仅扫描，未导出）')

  for (const item of value.hidden.slice(0, LIST_LIMIT)) {
    lines.push(`  隐藏 ${item.path} (${formatBytes(item.size)}) — ${REASON_TEXT[item.reason] ?? item.reason}`)
  }
  if (value.hidden.length > LIST_LIMIT) lines.push(`  …另有 ${value.hidden.length - LIST_LIMIT} 个隐藏文件`)

  for (const item of value.exported.slice(0, LIST_LIMIT)) {
    lines.push(`  已导出 ${item.file} (${formatBytes(item.bytes)})${describeMedia(item)}`)
  }
  if (value.exported.length > LIST_LIMIT) lines.push(`  …另有 ${value.exported.length - LIST_LIMIT} 个已导出文件`)

  if (value.outputDir) lines.push(`导出目录 ${value.outputDir}`)
  if (value.manifest) lines.push(`清单 ${value.manifest}`)
  for (const warning of value.warnings) lines.push(`注意：${warning}`)
  return [{ type: 'text', text: lines.join('\n') }]
}

const hiddenItemSchema = {
  type: 'object',
  additionalProperties: false,
  properties: {
    path: { type: 'string' },
    size: { type: 'integer' },
    reason: { type: 'string' },
    extension: { type: 'string' },
  },
  required: ['path', 'size', 'reason'],
}

const exportedItemSchema = {
  type: 'object',
  additionalProperties: false,
  properties: {
    file: { type: 'string' },
    source: { type: 'string' },
    bytes: { type: 'integer' },
    md5: { type: 'string' },
    durationSec: { type: 'number' },
    width: { type: 'integer' },
    height: { type: 'integer' },
    codec: { type: 'string' },
    audioCodec: { type: 'string' },
    plaintext: { type: 'boolean' },
    container: { type: 'string' },
  },
  required: ['file', 'source', 'bytes'],
}

const outputSchema = {
  type: 'object',
  additionalProperties: false,
  properties: {
    target: { type: 'string' },
    volume: {
      type: 'object',
      additionalProperties: false,
      properties: {
        label: { type: 'string' },
        system: { type: 'string' },
        blockSize: { type: 'integer' },
        bytes: { type: 'integer' },
        joliet: { type: 'boolean' },
      },
      required: ['label', 'blockSize', 'bytes', 'joliet'],
    },
    counts: {
      type: 'object',
      additionalProperties: false,
      properties: {
        media: { type: 'integer' },
        hidden: { type: 'integer' },
        visible: { type: 'integer' },
        exported: { type: 'integer' },
      },
      required: ['media', 'hidden', 'visible', 'exported'],
    },
    hidden: { type: 'array', items: hiddenItemSchema },
    exported: { type: 'array', items: exportedItemSchema },
    outputDir: { type: 'string' },
    manifest: { type: 'string' },
    warnings: { type: 'array', items: { type: 'string' } },
  },
  required: ['target', 'volume', 'counts', 'hidden', 'exported', 'warnings'],
}

/**
 * Repair sizes that a 32-bit authoring tool clamped to 2 GB - 1, or that run
 * past the disc into the next file. The MP4 box chain gives the real length.
 */
async function resolveSizes(source, volume, items) {
  const discBytes = volume.bytes
  for (let i = 0; i < items.length; i += 1) {
    const item = items[i]
    const start = item.extent * volume.blockSize
    const clamped = item.size >= 2147483647
    const overflows = start + item.size > discBytes
    if (!clamped && !overflows) continue
    let limit = discBytes - start
    for (let k = i + 1; k < items.length; k += 1) {
      const nextStart = items[k].extent * volume.blockSize
      if (nextStart > start && nextStart - start < limit) {
        limit = nextStart - start
        break
      }
    }
    if (limit <= 0) continue
    const read = (offset, length) => source.readAt(start + offset, length)
    const real = await containerLength(read, limit)
    item.size = real > 0 && real <= limit ? real : limit
  }
}

function validateInput(input) {  if (typeof input.target !== 'string' || input.target.trim() === '') {
    throw new Error('target must be a non-empty string: a drive letter such as "E:", a mounted disc folder such as "E:\\VIDEOS", or a path to an .iso image')
  }
  if (input.mode !== undefined && input.mode !== 'export' && input.mode !== 'scan') {
    throw new Error('mode must be "export" or "scan"')
  }
  if (input.outputDir !== undefined && typeof input.outputDir !== 'string') {
    throw new Error('outputDir must be a string')
  }
  if (input.extensions !== undefined && (!Array.isArray(input.extensions) || input.extensions.some((ext) => typeof ext !== 'string'))) {
    throw new Error('extensions must be an array of strings')
  }
  if (input.maxFiles !== undefined && (!Number.isInteger(input.maxFiles) || input.maxFiles < 1)) {
    throw new Error('maxFiles must be a positive integer')
  }
}

export function apply(ctx, config) {
  ctx.tools.register({
    name: 'export_hidden_media',
    description: [
      'Find video files hidden inside a CD/DVD or an ISO image and copy them out.',
      'Accepts a drive letter ("E:"), a folder on the mounted disc ("E:\\VIDEOS"), or an .iso image path.',
      'Detects the common hiding patterns: media present in the ISO 9660 tree but absent from the Joliet view, a Joliet entry that is only a tiny stub, and hidden directory-record flags.',
      'Use it when a disc shows only an autorun player executable yet holds gigabytes of data, or when a "protected" disc appears to contain no videos.',
      'Returns the hidden candidates, exports them to a writable directory, and for MP4 verifies the payload is plain, playable video rather than encrypted bytes.',
    ].join(' '),
    parameters: {
      type: 'object',
      additionalProperties: false,
      properties: {
        target: {
          type: 'string',
          description: 'Drive letter "E:", a folder on the mounted disc such as "E:\\VIDEOS", or the path to an .iso image. The drive letter is the most reliable input.',
        },
        outputDir: {
          type: 'string',
          description: 'Destination directory. Defaults to <home>/Videos/HiddenMediaExport/<disc label>, falling back to <workspace>/HiddenMediaExport/<disc label> when the host sandbox blocks writes elsewhere. Relative paths and "~" resolve against the home directory.',
        },
        mode: {
          type: 'string',
          enum: ['export', 'scan'],
          description: 'export copies the hidden media (default); scan only lists it.',
        },
        includeVisible: {
          type: 'boolean',
          description: 'Also export media that the normal directory view already shows.',
        },
        extensions: {
          type: 'array',
          items: { type: 'string' },
          description: 'Override the media extension allow-list, e.g. ["mp4","mkv"].',
        },
        overwrite: {
          type: 'boolean',
          description: 'Overwrite an existing destination file instead of picking a new name.',
        },
        keepTree: {
          type: 'boolean',
          description: 'Recreate the hidden directory hierarchy under outputDir instead of flattening.',
        },
        maxFiles: {
          type: 'integer',
          description: 'Export at most this many files, ordered by on-disc sector.',
        },
        probe: {
          type: 'boolean',
          description: 'Inspect exported MP4 files (default true) to confirm plaintext playback and report duration and dimensions.',
        },
      },
      required: ['target'],
    },
    output: { schema: outputSchema, render: renderText },
    async execute(args, exec) {
      const warnings = []
      const signal = exec?.signal
      const input = args ?? {}
      validateInput(input)
      const mode = input.mode === 'scan' ? 'scan' : 'export'
      let source
      try {
        source = await openSource(input.target)
        const volume = await readVolume(source)
        const extensions = Array.isArray(input.extensions) && input.extensions.length > 0
          ? input.extensions
          : (Array.isArray(config?.extensions) && config.extensions.length > 0 ? config.extensions : DEFAULT_MEDIA_EXTENSIONS)
        const result = classify(volume, { extensions })
        await resolveSizes(source, volume, result.candidates)

        const base = {
          target: source.display,
          volume: {
            label: volume.volumeId,
            system: volume.systemId,
            blockSize: volume.blockSize,
            bytes: volume.bytes,
            joliet: Boolean(volume.joliet),
          },
          counts: {
            media: result.summary.mediaTotal,
            hidden: result.summary.hidden,
            visible: result.summary.visible,
            exported: 0,
          },
          hidden: result.candidates.map((item) => ({
            path: item.path,
            size: item.size,
            reason: item.reason,
            extension: item.extension,
          })),
          exported: [],
          warnings,
        }
        const deviceBytes = source.size()
        if (source.kind === 'device' && deviceBytes && volume.bytes > 0
          && Math.abs(deviceBytes - volume.bytes) > 32 * 1024 * 1024) {
          warnings.push(`设备报告的容量 ${formatBytes(deviceBytes)} 与卷大小 ${formatBytes(volume.bytes)} 不一致，可能卷已截断`)
        }
        if (mode === 'scan') return base

        const exportable = (input.includeVisible === true
          ? [...result.candidates, ...result.visible].sort((a, b) => a.extent - b.extent)
          : result.candidates)
          .filter((item) => {
            if (item.reason !== 'multi-extent-unsupported') return true
            warnings.push(`跳过 ${item.path}：多区段文件暂不支持`)
            return false
          })
        if (exportable.length === 0) {
          if (result.visible.length > 0) warnings.push('没有隐藏媒体：该盘的媒体在 Joliet 视图中本来就可见，可加 includeVisible:true 一并导出')
          else warnings.push('没有发现可导出的媒体文件；若确定存在，可用 extensions 放宽扩展名再试')
          return base
        }

        const preferred = resolveOutputDir(input, config, volume.volumeId)
        const outputDir = await prepareOutputDir({
          preferred,
          explicit: Boolean(input.outputDir && String(input.outputDir).trim() !== ''),
          volumeId: volume.volumeId,
          exec,
          warnings,
        })
        base.outputDir = outputDir
        const limit = Number.isInteger(input.maxFiles) && input.maxFiles > 0
          ? input.maxFiles
          : exportable.length
        const selected = exportable.slice(0, limit)
        if (selected.length < exportable.length) {
          warnings.push(`仅导出前 ${selected.length} 个，共 ${exportable.length} 个`)
        }

        const used = new Map()
        for (const item of selected) {
          if (signal?.aborted) {
            warnings.push('导出已取消，已完成的文件保留在导出目录')
            break
          }
          try {
            const segments = item.path.split('/')
            const targetDir = input.keepTree === true
              ? path.join(outputDir, ...segments.slice(0, -1).map(sanitizeSegment))
              : outputDir
            const leafName = sanitizeSegment(segments[segments.length - 1])
            const copied = await exportOne({
              source,
              item: { ...item, name: leafName },
              blockSize: volume.blockSize,
              outputDir: targetDir,
              used,
              overwrite: input.overwrite === true,
              signal,
            })
            const entry = {
              file: copied.dest,
              source: item.path,
              bytes: copied.bytes,
              md5: copied.md5,
            }
            if (input.probe !== false) {
              try {
                const local = await readLocal(copied.dest)
                try {
                  const probe = await probeMedia(local.read, local.size)
                  if (probe.container) entry.container = probe.container
                  if (typeof probe.durationSec === 'number' && probe.durationSec > 0) entry.durationSec = probe.durationSec
                  if (Number.isInteger(probe.width) && probe.width > 0) entry.width = probe.width
                  if (Number.isInteger(probe.height) && probe.height > 0) entry.height = probe.height
                  if (probe.codec) entry.codec = probe.codec
                  if (probe.audioCodec) entry.audioCodec = probe.audioCodec
                  if (typeof probe.plaintext === 'boolean' && probe.container === 'mp4') entry.plaintext = probe.plaintext
                } finally {
                  await local.close()
                }
              } catch (error) {
                warnings.push(`校验 ${copied.fileName} 失败：${error.message}`)
              }
            }
            base.exported.push(entry)
            base.counts.exported = base.exported.length
          } catch (error) {
            if (signal?.aborted) {
              warnings.push('导出已取消，已完成的文件保留在导出目录')
              break
            }
            warnings.push(`导出 ${item.path} 失败：${error.message}`)
          }
        }

        try {
          await fsp.mkdir(outputDir, { recursive: true })
          const manifest = path.join(outputDir, 'export-manifest.json')
          await fsp.writeFile(manifest, JSON.stringify({
            ...base,
            generatedAt: new Date().toISOString(),
            incomplete: base.exported.length < selected.length,
          }, null, 2), 'utf8')
          base.manifest = manifest
        } catch (error) {
          warnings.push(`写入清单失败：${error.message}`)
        }
        return base
      } finally {
        if (source) await source.close()
      }
    },
  })
}
