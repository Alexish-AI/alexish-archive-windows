import { createHash } from 'node:crypto'

export class ArchiveError extends Error {
  constructor(code, message, options = {}) {
    super(message)
    this.name = 'ArchiveError'
    this.code = code
    this.status = options.status ?? null
    this.detail = options.detail ?? null
  }
}

/** The local Alexish Archive listens on IPv4 loopback and must be addressed without a path. */
export function normalizeArchiveUrl(input) {
  if (typeof input !== 'string' || input.trim().length === 0) {
    throw new ArchiveError('invalid_url', 'The archive URL is not configured')
  }
  let url
  try {
    url = new URL(input.trim())
  } catch {
    throw new ArchiveError('invalid_url', 'The archive URL is not valid')
  }
  if (url.protocol !== 'http:' || url.hostname !== '127.0.0.1' || url.port.length === 0 ||
      url.username.length > 0 || url.password.length > 0 || url.pathname !== '/' ||
      url.search.length > 0 || url.hash.length > 0) {
    throw new ArchiveError('invalid_url', 'Use the local address http://127.0.0.1:<port> shown by Alexish Archive')
  }
  return `${url.protocol}//${url.hostname}:${url.port}`
}

/** A stable UUID for resumable chunk uploads; retries use the same temporary object. */
export function deterministicUploadId(key) {
  const digest = createHash('sha256').update(String(key)).digest()
  digest[6] = (digest[6] & 0x0f) | 0x40
  digest[8] = (digest[8] & 0x3f) | 0x80
  const hex = digest.subarray(0, 16).toString('hex')
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`
}

function combinedSignal(signal, timeoutMs) {
  const timeout = AbortSignal.timeout(timeoutMs)
  if (!signal) return timeout
  if (typeof AbortSignal.any === 'function') return AbortSignal.any([signal, timeout])
  const controller = new AbortController()
  const abort = () => controller.abort(signal.reason ?? timeout.reason)
  signal.addEventListener('abort', abort, { once: true })
  timeout.addEventListener('abort', abort, { once: true })
  return controller.signal
}

function query(values) {
  const params = new URLSearchParams()
  for (const [key, value] of Object.entries(values)) {
    if (value !== undefined && value !== null) params.set(key, String(value))
  }
  return params.toString()
}

function responseError(status, detail) {
  if (status === 401 || status === 403) return new ArchiveError('unauthorized', 'Alexish Archive rejected the connection token', { status, detail })
  if (status === 404) return new ArchiveError('not_found', 'The requested Alexish Archive resource was not found', { status, detail })
  if (status === 409) return new ArchiveError('conflict', 'Alexish Archive reported a conflicting state', { status, detail })
  if (status >= 500) return new ArchiveError('archive_error', 'Alexish Archive could not complete the request', { status, detail })
  return new ArchiveError('http_error', `Alexish Archive returned HTTP ${status}`, { status, detail })
}

const DIRECT_UPLOAD_LIMIT = 1024 * 1024
const CHUNK_SIZE = 1024 * 1024

export class ArchiveClient {
  constructor({ url, token, tokenProvider = null, fetchImpl = globalThis.fetch, collection = 'collector' }) {
    this.url = normalizeArchiveUrl(url)
    if (typeof tokenProvider !== 'function' && (typeof token !== 'string' || token.length === 0)) {
      throw new ArchiveError('missing_token', 'The archive connection token is not configured')
    }
    if (token !== undefined && token !== null && typeof token !== 'string') {
      throw new ArchiveError('missing_token', 'The archive connection token is not configured')
    }
    if (typeof fetchImpl !== 'function') throw new TypeError('fetch is unavailable')
    this.token = typeof token === 'string' && token.length > 0 ? token : null
    this.tokenProvider = typeof tokenProvider === 'function' ? tokenProvider : null
    this.fetchImpl = fetchImpl
    this.collectionRole = collection
  }

  /**
   * Resolve the credential immediately before an outgoing request. The
   * provider re-reads the shared secure token file, so a token removed or
   * rotated by another plugin instance is never used for a new request. An
   * in-flight request cannot be recalled; it is aborted when the owner stops
   * or re-creates the engine after observing the change.
   */
  async currentToken(pathname, method) {
    if (!this.tokenProvider) return this.token
    let token
    try {
      token = await this.tokenProvider({ path: pathname, method })
    } catch (error) {
      if (error instanceof ArchiveError) throw error
      throw new ArchiveError('missing_token', 'The archive connection token is not configured', {
        detail: error?.message ?? String(error),
      })
    }
    if (typeof token !== 'string' || token.length === 0) {
      throw new ArchiveError('missing_token', 'The archive connection token is not configured')
    }
    this.token = token
    return token
  }

  async request(pathname, options = {}) {
    const {
      method = 'GET', json, body, signal, timeoutMs = 30_000, headers = {},
    } = options
    if (signal?.aborted) throw signal.reason ?? new DOMException('The operation was aborted', 'AbortError')
    const token = await this.currentToken(pathname, method)
    if (signal?.aborted) throw signal.reason ?? new DOMException('The operation was aborted', 'AbortError')
    const requestHeaders = { ...headers, Authorization: `Bearer ${token}` }
    let payload = body
    if (json !== undefined) {
      requestHeaders['Content-Type'] = 'application/json'
      payload = JSON.stringify(json)
    }
    let response
    try {
      response = await this.fetchImpl(`${this.url}${pathname}`, {
        method,
        headers: requestHeaders,
        body: payload,
        signal: combinedSignal(signal, timeoutMs),
      })
    } catch (error) {
      if (signal?.aborted) throw error
      throw new ArchiveError('network', 'Alexish Archive is unreachable', {
        detail: error?.message ?? String(error),
      })
    }
    if (!response.ok) {
      const detail = (await response.text().catch(() => '')).slice(0, 800)
      throw responseError(response.status, detail)
    }
    if (response.status === 204) return null
    const text = await response.text()
    if (text.length === 0) return null
    try {
      return JSON.parse(text)
    } catch {
      throw new ArchiveError('invalid_response', 'Alexish Archive returned an unrecognized response', { status: response.status, detail: text.slice(0, 200) })
    }
  }

  async listCollections(role = this.collectionRole, signal) {
    const value = await this.request(`/api/${role}/collections`, { signal })
    if (!Array.isArray(value)) throw new ArchiveError('invalid_response', 'Unexpected collection list from Alexish Archive')
    return value
  }

  async findCollection(name, role = 'collector', signal) {
    const collections = await this.listCollections(role, signal)
    return collections.find(item => item?.name === name) ?? null
  }

  async ingest(collectionId, chat, signal) {
    return await this.request(`/api/collector/ingest/${encodeURIComponent(collectionId)}`, {
      method: 'POST', json: chat, signal, timeoutMs: 120_000,
    })
  }

  async syncCheck(collectionId, body, signal) {
    return await this.request(`/api/collector/check/${encodeURIComponent(collectionId)}`, {
      method: 'POST', json: body, signal, timeoutMs: 120_000,
    })
  }

  async syncManifest(collectionId, body, signal) {
    return await this.request(`/api/collector/manifest/${encodeURIComponent(collectionId)}`, {
      method: 'POST', json: body, signal, timeoutMs: 120_000,
    })
  }

  async uploadBytes(messageId, external, name, mime, bytes, signal) {
    const data = Buffer.isBuffer(bytes) ? bytes : Buffer.from(bytes)
    if (data.length > DIRECT_UPLOAD_LIMIT) {
      return await this.uploadStream(messageId, external, name, mime, (async function* () { yield data })(), signal)
    }
    return await this.request(`/api/collector/files/${encodeURIComponent(messageId)}?${query({ external, name, mime })}`, {
      method: 'POST', body: data, signal, timeoutMs: 120_000,
      headers: { 'Content-Type': 'application/octet-stream' },
    })
  }

  async uploadStream(messageId, external, name, mime, source, signal) {
    const uploadId = deterministicUploadId(`${messageId}\u0000${external}`)
    let offset = 0
    let pending = Buffer.alloc(0)
    let receivedAny = false

    const send = async (chunk) => {
      await this.request(`/api/collector/uploads/${encodeURIComponent(messageId)}/${uploadId}?${query({ external, offset })}`, {
        method: 'POST', body: chunk, signal, timeoutMs: 120_000,
        headers: { 'Content-Type': 'application/octet-stream' },
      })
      offset += chunk.length
    }

    for await (const part of source) {
      const chunk = Buffer.isBuffer(part) ? part : Buffer.from(part)
      if (chunk.length === 0) continue
      receivedAny = true
      pending = pending.length === 0 ? chunk : Buffer.concat([pending, chunk])
      while (pending.length >= CHUNK_SIZE) {
        await send(pending.subarray(0, CHUNK_SIZE))
        pending = pending.subarray(CHUNK_SIZE)
      }
    }
    if (pending.length > 0) await send(pending)
    if (!receivedAny) {
      return await this.request(`/api/collector/files/${encodeURIComponent(messageId)}?${query({ external, name, mime })}`, {
        method: 'POST', body: Buffer.alloc(0), signal, timeoutMs: 120_000,
        headers: { 'Content-Type': 'application/octet-stream' },
      })
    }
    return await this.request(`/api/collector/uploads/${encodeURIComponent(messageId)}/${uploadId}/complete?${query({ external, name, mime, size: offset })}`, {
      method: 'POST', signal, timeoutMs: 120_000,
    })
  }

  async heartbeat(value, signal) {
    return await this.request('/api/collector/heartbeat', {
      method: 'POST', json: value, signal, timeoutMs: 15_000,
    })
  }
}
