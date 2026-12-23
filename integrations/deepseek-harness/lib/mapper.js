/**
 * Pure translation of DeepSeek Harness session events into Alexish Archive
 * `IncomingChat` material. Kept free of Cordis and Node IO so it can be tested
 * independently of the running Harness.
 */

export const SOURCE = 'DeepSeek Harness'
export const COLLECTION = 'DeepSeek Harness'
export const SURFACE_TYPES = new Set([
  'system/message',
  'developer/message',
  'user/message',
  'assistant/message',
  'tool/result',
])

export function eventTime(event) {
  const value = event?.time
  if (typeof value === 'number' && Number.isFinite(value)) {
    const date = new Date(value)
    if (!Number.isNaN(date.getTime())) return date.toISOString()
  }
  if (typeof value === 'string' && value.length > 0) {
    const date = new Date(value)
    if (!Number.isNaN(date.getTime())) return date.toISOString()
  }
  return null
}

export function sessionCreatedAt(header) {
  const value = header?.createdAt
  if (typeof value === 'number' && Number.isFinite(value)) {
    const date = new Date(value)
    if (!Number.isNaN(date.getTime())) return date.toISOString()
  }
  if (typeof value === 'string' && value.length > 0) {
    const date = new Date(value)
    if (!Number.isNaN(date.getTime())) return date.toISOString()
  }
  return null
}

const MIME_BY_EXTENSION = {
  png: 'image/png', jpg: 'image/jpeg', jpeg: 'image/jpeg', gif: 'image/gif',
  webp: 'image/webp', svg: 'image/svg+xml', bmp: 'image/bmp', ico: 'image/x-icon',
  pdf: 'application/pdf', txt: 'text/plain', md: 'text/markdown', json: 'application/json',
  xml: 'application/xml', csv: 'text/csv', html: 'text/html', htm: 'text/html',
  css: 'text/css', js: 'text/javascript', mjs: 'text/javascript', ts: 'text/typescript',
  py: 'text/x-python', sql: 'application/sql', yaml: 'application/yaml', yml: 'application/yaml',
  zip: 'application/zip', gz: 'application/gzip', '7z': 'application/x-7z-compressed',
  doc: 'application/msword', docx: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  xls: 'application/vnd.ms-excel', xlsx: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
  ppt: 'application/vnd.ms-powerpoint', pptx: 'application/vnd.openxmlformats-officedocument.presentationml.presentation',
  mp3: 'audio/mpeg', wav: 'audio/wav', ogg: 'audio/ogg', mp4: 'video/mp4', webm: 'video/webm',
}

export function mimeFromName(name) {
  if (typeof name !== 'string') return 'application/octet-stream'
  const slash = Math.max(name.lastIndexOf('/'), name.lastIndexOf('\\'))
  const leaf = slash >= 0 ? name.slice(slash + 1) : name
  const dot = leaf.lastIndexOf('.')
  if (dot < 0 || dot === leaf.length - 1) return 'application/octet-stream'
  return MIME_BY_EXTENSION[leaf.slice(dot + 1).toLowerCase()] ?? 'application/octet-stream'
}

function nameFromImage(ref) {
  if (typeof ref?.name === 'string' && ref.name.trim().length > 0) return ref.name
  const extension = String(ref?.mediaType ?? '').split('/')[1]?.replace('jpeg', 'jpg') || 'png'
  return `${String(ref?.attachmentId ?? 'image')}.${extension}`
}

/** Return the visible text and reasoning text of one DSH message. */
export function messageText(content) {
  if (typeof content === 'string') return content.trim()
  if (!Array.isArray(content)) return ''
  const parts = []
  for (const block of content) {
    if ((block?.type === 'text' || block?.type === 'reasoning') && typeof block.text === 'string') {
      parts.push(block.text)
    }
  }
  return parts.join('\n').trim()
}

/** Extract durable image and file references from one DSH message content array. */
export function extractAttachments(content) {
  if (!Array.isArray(content)) return []
  const found = new Map()
  for (const block of content) {
    if (!block || (block.type !== 'image' && block.type !== 'file')) continue
    const attachment = block.attachment
    if (!attachment || typeof attachment !== 'object' || typeof attachment.attachmentId !== 'string') continue
    const id = attachment.attachmentId
    if (found.has(id)) continue
    if (block.type === 'image') {
      found.set(id, {
        id,
        kind: 'image',
        name: nameFromImage(attachment),
        mime: typeof attachment.mediaType === 'string' ? attachment.mediaType : 'application/octet-stream',
        raw: { type: 'image', attachment },
        ref: attachment,
      })
    } else {
      const name = typeof attachment.name === 'string' && attachment.name.length > 0
        ? attachment.name
        : id
      found.set(id, {
        id,
        kind: 'file',
        name,
        mime: mimeFromName(name),
        raw: { type: 'file', attachment },
        ref: attachment,
      })
    }
  }
  return [...found.values()]
}

function roleForType(type) {
  switch (type) {
    case 'system/message': return 'system'
    case 'developer/message': return 'developer'
    case 'user/message': return 'user'
    case 'assistant/message': return 'assistant'
    case 'tool/result': return 'tool'
    default: return 'unknown'
  }
}

/** DSH stores a user message directly as event data and the other surface messages under `message`. */
function surfaceMessage(type, data) {
  if (!data || typeof data !== 'object') return null
  if (type === 'user/message') {
    return typeof data.role === 'string' ? data : data.message ?? null
  }
  return data.message ?? null
}

function sourceId(event, id) {
  const value = id ?? event?.seq ?? `${event?.type ?? 'event'}:${event?.time ?? '0'}`
  return String(value)
}

/**
 * Map one committed DSH event to either an archive message or a technical
 * event. Surface messages without text or files are kept as technical events,
 * so no committed record is dropped.
 */
export function mapEvent(event) {
  if (!event || typeof event !== 'object') return null
  const type = typeof event.type === 'string' ? event.type : 'unknown'
  if (SURFACE_TYPES.has(type) && event.data && typeof event.data === 'object') {
    const message = surfaceMessage(type, event.data)
    if (message && typeof message === 'object') {
      const text = messageText(message.content)
      const attachments = extractAttachments(message.content)
      if (text.length > 0 || attachments.length > 0) {
        const id = `dsh-message:${sourceId(event, message.id)}`
        return {
          kind: 'message',
          message: {
            id,
            role: typeof message.role === 'string' ? message.role : roleForType(type),
            text,
            raw: event,
            parentId: null,
            time: eventTime(event),
            attachments: attachments.map(({ id: attachmentId, name, mime, raw }) => ({
              id: attachmentId,
              name,
              mime,
              raw,
            })),
          },
          uploads: attachments.map(attachment => ({ ...attachment, messageId: id })),
        }
      }
    }
  }
  const sequence = sourceId(event, event.seq)
  return {
    kind: 'event',
    event: {
      id: `dsh-event:${sequence}`,
      kind: `dsh:${type}`,
      payload: event,
      time: eventTime(event),
    },
  }
}

export function sessionHeaderEvent(header) {
  if (!header || typeof header !== 'object') return null
  return {
    id: 'dsh-session-header',
    kind: 'dsh:session-header',
    payload: header,
    time: sessionCreatedAt(header),
  }
}

export function inferModel(events) {
  let latest = null
  for (const event of events ?? []) {
    const model = event?.type === 'request/context'
      ? event.data?.model
      : event?.type === 'assistant/message'
        ? event.data?.message?.source?.model
        : event?.type === 'request/header'
          ? event.data?.header?.config?.model
          : undefined
    if (typeof model === 'string' && model.trim().length > 0) latest = model.trim().slice(0, 500)
  }
  return latest
}

export function firstUserText(events) {
  for (const event of events ?? []) {
    if (event?.type !== 'user/message') continue
    const text = messageText(surfaceMessage('user/message', event.data)?.content)
    if (text.length > 0) return text
  }
  return ''
}

/** The best title carried by DSH itself or by the first human prompt, without the session-id fallback. */
export function authoritativeTitle(events, titleSnapshot) {
  const supplied = typeof titleSnapshot === 'string'
    ? titleSnapshot
    : typeof titleSnapshot?.title === 'string' ? titleSnapshot.title : ''
  const source = supplied.trim() || firstUserText(events)
  const normalized = source.replace(/\s+/g, ' ').trim()
  return normalized.length > 0 ? normalized.slice(0, 160) : null
}

export function chatTitle(events, titleSnapshot, sessionId) {
  const normalized = authoritativeTitle(events, titleSnapshot)
  if (normalized) return normalized
  return `${SOURCE} ${String(sessionId ?? '').slice(0, 8)}`.trim()
}

/** Detect a gap in a sequence of saved DSH event sequence numbers. */
export function firstMissingSeq(pending, cursor) {
  if (!pending || pending.length === 0) return null
  const sequences = [...new Set(pending.map(event => Number(event.seq)).filter(Number.isFinite))].sort((a, b) => a - b)
  if (sequences.length === 0) return null
  return sequences[0] > cursor + 1 ? cursor + 1 : null
}
