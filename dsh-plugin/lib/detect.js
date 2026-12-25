export const DEFAULT_MEDIA_EXTENSIONS = [
  'mp4', 'm4v', 'mkv', 'webm', 'avi', 'divx', 'mov', 'wmv', 'asf', 'flv', 'f4v',
  'mpg', 'mpeg', 'm2v', 'vob', 'ts', 'm2ts', 'mts', 'rm', 'rmvb', '3gp', 'ogv', 'ogm',
]

export function extensionOf(name) {
  const dot = name.lastIndexOf('.')
  if (dot <= 0 || dot === name.length - 1) return ''
  return name.slice(dot + 1).toLowerCase()
}

function normalizePath(value) {
  return value.replace(/\\/gu, '/').replace(/^\/+/u, '').replace(/\/+$/u, '').toLowerCase()
}

/**
 * Compare the two directory views and classify every media file.
 *
 * `not-in-joliet` and `joliet-stub` are the signatures of a disc that hides its
 * payload behind a fake Joliet entry; `hidden-flag` covers plain attribute
 * hiding. Files that both trees agree on are reported as visible.
 */
export function classify(volume, { extensions = DEFAULT_MEDIA_EXTENSIONS } = {}) {
  const allowed = new Set(extensions.map((ext) => ext.replace(/^\./u, '').toLowerCase()))
  const jolietEntries = volume.joliet?.entries ?? []
  const jolietIndex = new Map()
  for (const entry of jolietEntries) {
    if (entry.isDir) continue
    jolietIndex.set(normalizePath(entry.path), entry)
  }

  const candidates = []
  const visible = []
  const seen = new Set()

  const push = (entry, reason, tree) => {
    const key = `${entry.extent}:${entry.size}`
    if (seen.has(key)) return
    seen.add(key)
    const item = {
      path: entry.path,
      name: entry.name,
      extent: entry.extent,
      size: entry.size,
      flags: entry.flags,
      extension: extensionOf(entry.name),
      reason,
      tree,
      hidden: true,
    }
    if (reason === 'visible') visible.push(item)
    else candidates.push(item)
  }

  for (const entry of volume.primary.entries) {
    if (entry.isDir) continue
    if (!allowed.has(extensionOf(entry.name))) continue
    if (entry.multiExtent) {
      push(entry, 'multi-extent-unsupported', 'primary')
      continue
    }
    const twin = volume.joliet ? jolietIndex.get(normalizePath(entry.path)) : undefined
    let reason
    if (!volume.joliet) reason = entry.hidden ? 'hidden-flag' : 'visible'
    else if (!twin) reason = 'not-in-joliet'
    else if (twin.extent !== entry.extent || twin.size !== entry.size) reason = 'joliet-stub'
    else if (twin.hidden || entry.hidden) reason = 'hidden-flag'
    else reason = 'visible'
    push(entry, reason, 'primary')
  }

  if (volume.joliet) {
    for (const entry of jolietEntries) {
      if (entry.isDir || entry.multiExtent) continue
      if (!allowed.has(extensionOf(entry.name))) continue
      if (!entry.hidden) continue
      push(entry, 'joliet-hidden-only', 'joliet')
    }
  }

  candidates.sort((a, b) => a.extent - b.extent)
  visible.sort((a, b) => a.extent - b.extent)

  return {
    candidates,
    visible,
    summary: {
      mediaTotal: candidates.length + visible.length,
      hidden: candidates.length,
      visible: visible.length,
    },
  }
}
