import { createHash } from 'node:crypto'

function compare(left, right) {
  return left < right ? -1 : left > right ? 1 : 0
}

export function base64url(value) {
  return Buffer.from(String(value), 'utf8').toString('base64url')
}

export function textHash(value) {
  return createHash('sha256').update(String(value), 'utf8').digest('hex')
}

function canonicalNumber(value) {
  if (!Number.isFinite(value)) return String(value)
  if (Object.is(value, -0)) return '0'
  if (Number.isInteger(value) && Math.abs(value) < 1e21) return String(value)
  let text = String(value)
  if (text.includes('e')) {
    const [mantissa, exponent] = text.split('e')
    const sign = exponent.startsWith('-') ? '-' : exponent.startsWith('+') ? '+' : ''
    const digits = exponent.replace(/^[+-]/, '').replace(/^0+(?=\d)/, '')
    text = `${mantissa}e${sign}${digits}`
  }
  return text
}

/**
 * Small canonical JSON encoding for hashing original DSH payloads. It does not
 * depend on object key order, whitespace or JSON string escaping policy, which
 * keeps the Node.js and .NET implementations byte-for-byte identical.
 *
 * Values are tagged: z=null, b=boolean, n=number, s=base64url(string),
 * a[..]=array, o{key:value,..}=object with ordinal-sorted keys.
 */
export function canonicalJson(value) {
  if (value === null || value === undefined) return 'z'
  if (typeof value === 'boolean') return value ? 'b1' : 'b0'
  if (typeof value === 'number') return `n${canonicalNumber(value)}`
  if (typeof value === 'bigint') return `n${value.toString()}`
  if (typeof value === 'string') return `s${base64url(value)}`
  if (Array.isArray(value)) return `a[${value.map(canonicalJson).join(',')}]`
  if (typeof value === 'object') {
    const keys = Object.keys(value).filter(key => value[key] !== undefined).sort(compare)
    return `o{${keys.map(key => `${base64url(key)}:${canonicalJson(value[key])}`).join(',')}}`
  }
  return 'z'
}

function sha256(value) {
  return createHash('sha256').update(value, 'utf8').digest('hex')
}

/** Hash the complete stored message version: extracted text and original event JSON. */
export function messageVersionHash(text, raw) {
  return sha256(canonicalJson(['message', String(text ?? ''), raw ?? {}]))
}

/**
 * Hash a complete technical event version: kind, original event JSON and, when
 * supplied, its source timestamp. The archive stores timestamptz with microsecond
 * precision; DSH supplies millisecond dates, so six UTC fractional digits are
 * deterministic on both sides. A missing timestamp keeps the original vector.
 */
export function eventVersionHash(kind, payload, sourceTime = null) {
  const fields = ['event', String(kind ?? ''), payload ?? {}]
  if (sourceTime !== null && sourceTime !== undefined) {
    const date = new Date(sourceTime)
    if (Number.isNaN(date.getTime())) throw new TypeError('Invalid event source time')
    fields.push(date.toISOString().replace(/\.(\d{3})Z$/, '.$1000Z'))
  }
  return sha256(canonicalJson(fields))
}

/**
 * Canonical history digest shared with the archive's SyncDigest class.
 * All variable strings are base64url or lowercase SHA-256 hex, so JSON.stringify
 * and System.Text.Json emit the same bytes.
 *
 * messages: [{ id, hashes: [messageVersionHash...] }]
 * events:   [{ id, hash: eventVersionHash }]
 * attachments: [{ message, id }]
 */
export function checkpointDigest({ messages = [], events = [], attachments = [] } = {}) {
  const grouped = new Map()
  for (const message of messages) {
    const id = String(message.id)
    if (!grouped.has(id)) grouped.set(id, new Set())
    for (const hash of message.hashes ?? []) grouped.get(id).add(hash)
  }
  const messageEntries = [...grouped.entries()]
    .sort((left, right) => compare(left[0], right[0]))
    .map(([id, hashes]) => [base64url(id), [...hashes].sort(compare)])
  const eventMap = new Map()
  for (const event of events) {
    const item = typeof event === 'string' ? { id: event, hash: '' } : event
    const id = String(item.id)
    if (eventMap.has(id)) continue
    eventMap.set(id, String(item.hash ?? item.hashes?.[0] ?? ''))
  }
  const eventEntries = [...eventMap.entries()]
    .sort((left, right) => compare(left[0], right[0]))
    .map(([id, hash]) => [base64url(id), hash])
  const attachmentPairs = new Map()
  for (const item of attachments) {
    const message = String(item.message ?? item.messageId)
    const id = String(item.id ?? item.attachmentId)
    attachmentPairs.set(`${message}\u0000${id}`, [message, id])
  }
  const attachmentEntries = [...attachmentPairs.values()]
    .sort((left, right) => compare(left[0], right[0]) || compare(left[1], right[1]))
    .map(([message, id]) => [base64url(message), base64url(id)])
  const canonical = JSON.stringify([2, messageEntries, eventEntries, attachmentEntries])
  return sha256(canonical)
}
