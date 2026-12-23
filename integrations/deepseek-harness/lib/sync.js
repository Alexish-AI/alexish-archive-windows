import { ArchiveError } from './archive-client.js'
import {
  SOURCE, mapEvent, sessionHeaderEvent, inferModel, chatTitle, authoritativeTitle, sessionCreatedAt,
} from './mapper.js'
import { checkpointDigest, messageVersionHash, eventVersionHash } from './checkpoint.js'

const DEFAULTS = {
  maxMessagesPerPacket: 200,
  maxEventsPerPacket: 500,
  maxPacketBytes: 16 * 1024 * 1024,
  maxBufferedEvents: 2000,
  flushDebounceMs: 300,
  retryBaseMs: 2000,
  retryMaxMs: 60_000,
  reconcileIntervalMs: 6 * 60 * 60 * 1000,
  manifestMessagesPerRequest: 5_000,
  manifestEventsPerRequest: 5_000,
  manifestAttachmentsPerRequest: 10_000,
}

const GLOBAL_ARCHIVE_ERRORS = new Set([
  'network', 'unauthorized', 'collection_missing', 'invalid_url', 'missing_token',
])

function cloneStatus(status) {
  return {
    state: status.state,
    phase: status.phase,
    lastSuccessAt: status.lastSuccessAt,
    lastError: status.lastError ? { ...status.lastError } : null,
    pendingSessions: status.pendingSessions,
    failedSessions: status.failedSessions,
    scan: status.scan ? { ...status.scan } : null,
    currentSession: status.currentSession,
    sent: { ...status.sent },
  }
}

function errorInfo(error) {
  if (error instanceof ArchiveError) {
    const detail = [error.message, error.detail].filter(Boolean).join(': ')
    return { code: error.code, detail }
  }
  if (error?.name === 'TimeoutError') return { code: 'network', detail: error.message }
  if (error?.name === 'AbortError') return { code: 'cancelled', detail: null }
  if (['ECONNREFUSED', 'ECONNRESET', 'ENOTFOUND', 'EHOSTUNREACH', 'EPIPE'].includes(error?.code)) {
    return { code: 'network', detail: error?.message || String(error) }
  }
  return { code: 'error', detail: error?.message || String(error) }
}

/**
 * Errors that affect the whole archive connection and are retried by the outer
 * loop. A malformed record, a local mapping failure and an HTTP 5xx on one
 * chat are session-local: they must be retried without stopping other chats.
 */
function isGlobalError(error) {
  if (error?.name === 'AbortError') return false
  if (error instanceof ArchiveError) return GLOBAL_ARCHIVE_ERRORS.has(error.code)
  return ['ECONNREFUSED', 'ECONNRESET', 'ENOTFOUND', 'EHOSTUNREACH', 'EPIPE'].includes(error?.code)
}

/** Older archives do not have the checkpoint routes; keep full replay usable. */
function isMissingEndpoint(error) {
  return error instanceof ArchiveError &&
    (error.code === 'not_found' || (error.code === 'http_error' && error.status === 405))
}

function sortEvents(events) {
  return events.slice().sort((left, right) => Number(left?.seq) - Number(right?.seq))
}

/**
 * Newer archives report which attachment refs have no file yet. Older archives
 * omit the field; in that case every upload is sent for compatibility.
 */
function pendingUploads(uploads, receipt) {
  if (!Array.isArray(uploads)) return []
  const missing = receipt?.missingAttachments
  if (!missing || typeof missing !== 'object' || Array.isArray(missing)) return uploads
  return uploads.filter(upload => {
    const ids = missing[upload.messageId]
    return Array.isArray(ids) && ids.includes(upload.id)
  })
}

function mapEntries(events) {
  return events.map(event => {
    const sequence = Number(event?.seq)
    return { mapped: mapEvent(event), sequence: Number.isFinite(sequence) ? sequence : null }
  })
}

function historyManifest(entries, header) {
  const messages = new Map()
  const events = new Map()
  const attachments = new Map()
  for (const entry of entries) {
    const mapped = entry.mapped
    if (!mapped) continue
    if (mapped.kind === 'message') {
      const message = mapped.message
      if (!messages.has(message.id)) messages.set(message.id, new Set())
      messages.get(message.id).add(messageVersionHash(message.text, message.raw))
      for (const upload of mapped.uploads ?? []) {
        attachments.set(`${upload.messageId}\u0000${upload.id}`, { message: upload.messageId, id: upload.id })
      }
    } else {
      events.set(mapped.event.id, eventVersionHash(mapped.event.kind, mapped.event.payload, mapped.event.time))
    }
  }
  const headerEvent = sessionHeaderEvent(header)
  if (headerEvent) events.set(headerEvent.id, eventVersionHash(headerEvent.kind, headerEvent.payload, headerEvent.time))
  return {
    messages: [...messages.entries()].map(([id, hashes]) => ({ id, hashes: [...hashes] })),
    events: [...events.entries()].map(([id, hash]) => ({ id, hash })),
    attachments: [...attachments.values()],
  }
}

function chunk(items, size) {
  const result = []
  for (let index = 0; index < items.length; index += size) result.push(items.slice(index, index + size))
  return result
}

function selectSubset(entries, manifest) {
  const missingMessages = new Set(manifest?.missingMessages ?? [])
  const missingHashes = manifest?.missingHashes ?? {}
  const missingEvents = new Set(manifest?.missingEvents ?? [])
  const selected = []
  for (const entry of entries) {
    const mapped = entry.mapped
    if (!mapped) continue
    if (mapped.kind === 'message') {
      const id = mapped.message.id
      if (missingMessages.has(id)) {
        selected.push(entry)
        continue
      }
      const hashes = missingHashes[id]
      if (Array.isArray(hashes) && hashes.includes(messageVersionHash(mapped.message.text, mapped.message.raw))) {
        selected.push(entry)
      }
    } else if (missingEvents.has(mapped.event.id)) {
      selected.push(entry)
    }
  }
  return { entries: selected, includeHeader: missingEvents.has('dsh-session-header') }
}

/** Build archive packets while keeping each packet comfortably below the HTTP limits. */
function buildPackets(entries, metadata, options) {
  const packets = []
  let current = { messages: [], events: [], uploads: new Map(), maxSeq: null, bytes: 0 }
  const finish = () => {
    if (current.messages.length === 0 && current.events.length === 0) return
    packets.push({
      messages: current.messages,
      events: current.events,
      uploads: [...current.uploads.values()],
      maxSeq: current.maxSeq,
    })
    current = { messages: [], events: [], uploads: new Map(), maxSeq: null, bytes: 0 }
  }
  if (metadata.includeHeader) {
    const headerEvent = sessionHeaderEvent(metadata.header)
    if (headerEvent) {
      current.events.push(headerEvent)
      current.bytes += Buffer.byteLength(JSON.stringify(headerEvent))
    }
  }
  for (const entry of entries) {
    const mapped = entry.mapped
    const sequence = entry.sequence
    if (!mapped) {
      if (Number.isFinite(sequence)) current.maxSeq = Math.max(current.maxSeq ?? -1, sequence)
      continue
    }
    const itemSize = Buffer.byteLength(JSON.stringify(mapped))
    const wouldExceed = current.bytes + itemSize > options.maxPacketBytes
    const countsWouldExceed = mapped.kind === 'message'
      ? current.messages.length >= options.maxMessagesPerPacket
      : current.events.length >= options.maxEventsPerPacket
    if ((wouldExceed || countsWouldExceed) && (current.messages.length > 0 || current.events.length > 0)) finish()
    if (mapped.kind === 'message') {
      current.messages.push(mapped.message)
      for (const upload of mapped.uploads ?? []) {
        const key = `${upload.messageId}\u0000${upload.id}`
        if (!current.uploads.has(key)) current.uploads.set(key, upload)
      }
    } else {
      current.events.push(mapped.event)
    }
    current.bytes += itemSize
    if (Number.isFinite(sequence)) current.maxSeq = Math.max(current.maxSeq ?? -1, sequence)
  }
  finish()
  return packets
}

export class SyncEngine {
  constructor({
    config, state, client, source, attachments, logger = console, loggerPrefix = 'alexish-archive-dsh',
  }) {
    this.config = config
    this.state = state
    this.client = client
    this.source = source
    this.attachments = attachments
    this.logger = logger
    this.loggerPrefix = loggerPrefix
    this.options = { ...DEFAULTS, ...(config.options ?? {}) }
    this.sourceName = SOURCE
    this.collectionName = config.collection
    this.account = config.account
    this.targetKey = config.targetKey
    this.includeSubagents = config.includeSubagents !== false
    this.initialized = false
    this.abortController = null
    this.loopPromise = null
    this.wakeResolvers = new Set()
    this.fullScan = false
    this.targeted = new Set()
    this.live = new Map()
    this.collectionId = null
    this.flushTimer = null
    this.reconcileTimer = null
    this.consecutiveFailures = 0
    // Per-session retry state. A session with a pending timer is not selected
    // again until that timer fires, so one bad session cannot spin the loop.
    this.retries = new Map()
    this.metadataRefresh = new Set()
    this.metadata = new Map()
    this.origins = new Map()
    this.checkpointSupported = typeof client?.syncCheck === 'function' &&
      typeof client?.syncManifest === 'function'
    this.status = {
      state: 'idle', phase: null, lastSuccessAt: null, lastError: null, pendingSessions: 0,
      failedSessions: 0, scan: null, currentSession: null,
      sent: { sessions: 0, messages: 0, events: 0, attachments: 0 },
    }
  }

  async initialize() {
    if (this.initialized) return
    try {
      await this.state.load()
    } catch (error) {
      if (error?.code !== 'state_invalid') throw error
      // Cursors are only a live-update optimisation. Starting empty re-sends
      // history, and the archive ignores every already accepted message and event by ID.
      await this.state.reset()
      this.logger?.warn?.(`[${this.loggerPrefix}] sync state was invalid and has been reset`)
    }
    await this.state.ensureTarget(this.targetKey)
    this.initialized = true
  }

  /** Start the background worker; the initial pass reconciles the complete history. */
  async start() {
    await this.initialize()
    if (this.loopPromise) return
    this.fullScan = true
    this.abortController = new AbortController()
    if (this.options.reconcileIntervalMs > 0) {
      this.reconcileTimer = setInterval(() => {
        // A full reconciliation deliberately ignores local cursors. This is
        // what restores missing history after an archive backup rollback.
        this.fullScan = true
        this.kick()
      }, this.options.reconcileIntervalMs)
      this.reconcileTimer.unref?.()
    }
    this.loopPromise = this.runLoop(this.abortController.signal)
  }

  async stop() {
    if (this.reconcileTimer) {
      clearInterval(this.reconcileTimer)
      this.reconcileTimer = null
    }
    this.abortController?.abort()
    if (this.flushTimer) {
      clearTimeout(this.flushTimer)
      this.flushTimer = null
    }
    for (const entry of this.retries.values()) {
      if (entry.timer) clearTimeout(entry.timer)
    }
    this.retries.clear()
    this.metadataRefresh.clear()
    this.origins.clear()
    this.kick()
    if (this.loopPromise) {
      await this.loopPromise.catch(() => {})
      this.loopPromise = null
    }
  }

  scanNow() {
    this.fullScan = true
    this.kick()
  }

  /** Queue one already committed live event. The DSH log remains the recovery source. */
  notifyEvent(sessionId, event, context = {}) {
    if (typeof sessionId !== 'string' || sessionId.length === 0 || !event || !Number.isFinite(Number(event.seq))) return
    if (context?.origin) this.origins.set(sessionId, context.origin)
    if (!this.includeSubagents &&
        (context?.origin === 'subagent' || this.origins.get(sessionId) === 'subagent')) return
    this.noteMetadataEvent(sessionId, event)
    let buffer = this.live.get(sessionId)
    if (!buffer) {
      buffer = new Map()
      this.live.set(sessionId, buffer)
    }
    buffer.set(Number(event.seq), event)
    if (buffer.size > this.options.maxBufferedEvents) {
      buffer.clear()
      this.live.delete(sessionId)
      this.targeted.add(sessionId)
      this.scheduleFlush()
      return
    }
    this.scheduleFlush()
  }

  noteMetadataEvent(sessionId, event) {
    const type = typeof event?.type === 'string' ? event.type : ''
    const current = this.metadata.get(sessionId)
    if (type === 'session/title') {
      if (typeof event.data?.title === 'string' && current?.title !== event.data.title.slice(0, 160)) {
        this.requestMetadata(sessionId)
      }
      return
    }
    if (type === 'assistant/message' && typeof event.data?.message?.source?.model === 'string') {
      if (current?.model !== event.data.message.source.model.trim().slice(0, 500)) this.requestMetadata(sessionId)
      return
    }
    if (type === 'request/context' && typeof event.data?.model === 'string') {
      if (current?.model !== event.data.model.trim().slice(0, 500)) this.requestMetadata(sessionId)
      return
    }
    if (type === 'user/message' && !current?.titleAuthoritative) this.requestMetadata(sessionId)
  }

  requestMetadata(sessionId) {
    if (this.isWaiting(sessionId)) return
    this.metadataRefresh.add(sessionId)
  }

  scheduleFlush() {
    if (this.flushTimer) return
    this.flushTimer = setTimeout(() => {
      this.flushTimer = null
      this.kick()
    }, this.options.flushDebounceMs)
    this.flushTimer.unref?.()
  }

  kick() {
    for (const resolve of this.wakeResolvers) resolve()
    this.wakeResolvers.clear()
  }

  waitForWake(signal) {
    if (signal.aborted) return Promise.resolve()
    return new Promise(resolve => {
      let settled = false
      const finish = () => {
        if (settled) return
        settled = true
        this.wakeResolvers.delete(wake)
        signal.removeEventListener('abort', finish)
        resolve()
      }
      const wake = () => finish()
      this.wakeResolvers.add(wake)
      signal.addEventListener('abort', finish, { once: true })
    })
  }

  sleep(ms, signal) {
    if (signal.aborted) return Promise.resolve()
    return new Promise(resolve => {
      const timer = setTimeout(() => {
        signal.removeEventListener('abort', abort)
        resolve()
      }, ms)
      timer.unref?.()
      const abort = () => {
        clearTimeout(timer)
        resolve()
      }
      signal.addEventListener('abort', abort, { once: true })
    })
  }

  hasBuffered() {
    for (const [sessionId, buffer] of this.live) {
      if (buffer.size > 0 && !this.isWaiting(sessionId)) return true
    }
    return false
  }

  hasTargetedWork() {
    for (const sessionId of this.targeted) if (!this.isWaiting(sessionId)) return true
    return false
  }

  isWaiting(sessionId) {
    return Boolean(this.retries.get(sessionId)?.timer)
  }

  sessionErrors() {
    return [...this.retries.entries()]
      .filter(([, entry]) => entry.error)
      .map(([sessionId, entry]) => ({ sessionId, ...entry }))
  }

  pendingSessions() {
    const pending = new Set(this.targeted)
    for (const [sessionId, buffer] of this.live) if (buffer.size > 0) pending.add(sessionId)
    for (const sessionId of this.retries.keys()) pending.add(sessionId)
    for (const sessionId of this.metadataRefresh) pending.add(sessionId)
    return pending.size + (this.fullScan ? 1 : 0)
  }

  publishStatus() {
    this.status.pendingSessions = this.pendingSessions()
    this.status.failedSessions = this.sessionErrors().length
  }

  setIdle() {
    if (this.status.state !== 'error') {
      this.status.state = 'idle'
      this.status.phase = null
      this.status.currentSession = null
    }
    this.publishStatus()
  }

  noteError(error) {
    this.status.state = 'error'
    this.status.lastError = errorInfo(error)
    this.status.phase = null
    this.publishStatus()
    this.logger?.warn?.(`[${this.loggerPrefix}] sync failed: ${this.status.lastError.code}`)
  }

  scheduleRetry(sessionId, { error = null, mode = 'targeted' } = {}) {
    let entry = this.retries.get(sessionId)
    if (!entry) {
      entry = { attempts: 0, error: null, mode, timer: null }
      this.retries.set(sessionId, entry)
    }
    if (error) entry.error = error
    entry.mode = mode
    if (entry.timer) return
    entry.attempts += 1
    const delay = Math.min(this.options.retryMaxMs, this.options.retryBaseMs * 2 ** Math.min(entry.attempts - 1, 6))
    entry.timer = setTimeout(() => {
      entry.timer = null
      if (entry.mode === 'metadata') this.metadataRefresh.add(sessionId)
      else this.targeted.add(sessionId)
      this.kick()
    }, delay)
    entry.timer.unref?.()
  }

  markSessionFailure(sessionId, error) {
    this.scheduleRetry(sessionId, { error, mode: 'targeted' })
  }

  deferSession(sessionId) {
    this.scheduleRetry(sessionId, { mode: 'targeted' })
  }

  retryMetadata(sessionId, error) {
    this.scheduleRetry(sessionId, { error, mode: 'metadata' })
  }

  clearRetry(sessionId) {
    const entry = this.retries.get(sessionId)
    if (entry?.timer) clearTimeout(entry.timer)
    this.retries.delete(sessionId)
  }

  async runLoop(signal) {
    while (!signal.aborted) {
      if (!this.fullScan && !this.hasTargetedWork() && !this.hasBuffered() && this.metadataRefresh.size === 0) {
        this.setIdle()
        await this.waitForWake(signal)
        continue
      }
      if (this.status.state === 'error') this.status.state = 'idle'
      this.status.lastError = null
      try {
        this.status.state = 'syncing'
        await this.processWork(signal)
        this.consecutiveFailures = 0
        const failures = this.sessionErrors()
        if (failures.length > 0) {
          this.status.state = 'error'
          this.status.lastError = failures[failures.length - 1].error
          this.status.phase = null
          this.status.currentSession = null
          this.publishStatus()
        } else {
          this.status.lastError = null
          this.status.lastSuccessAt = new Date().toISOString()
          if (!signal.aborted) this.setIdle()
        }
      } catch (error) {
        if (signal.aborted) break
        if (isGlobalError(error)) this.fullScan = true
        this.noteError(error)
        const delay = Math.min(
          this.options.retryMaxMs,
          this.options.retryBaseMs * 2 ** Math.min(this.consecutiveFailures, 6),
        )
        this.consecutiveFailures += 1
        await this.sleep(delay, signal)
      }
    }
  }

  async processWork(signal) {
    await this.ensureCollection(signal)
    if (this.fullScan) {
      this.fullScan = false
      await this.scanAll({ signal })
    }
    await this.processTargeted(signal)
    await this.processLive(signal)
    await this.processMetadata(signal)
    // A metadata update may discover that the archive is missing the chat and
    // queue it for a full history replay.
    await this.processTargeted(signal)
  }

  async processTargeted(signal) {
    while (this.targeted.size > 0) {
      if (signal.aborted) return
      const id = [...this.targeted].find(sessionId => !this.isWaiting(sessionId))
      if (!id) return
      this.targeted.delete(id)
      this.status.state = 'syncing'
      this.status.phase = 'session'
      this.status.currentSession = id
      try {
        await this.syncSessionFromLog(id, signal)
        if (!this.isWaiting(id)) this.clearRetry(id)
      } catch (error) {
        if (signal.aborted) return
        if (isGlobalError(error)) {
          this.targeted.add(id)
          throw error
        }
        this.markSessionFailure(id, error)
      }
      this.publishStatus()
    }
  }

  async processLive(signal) {
    const buffered = [...this.live.keys()].filter(id => (this.live.get(id)?.size ?? 0) > 0)
    for (const id of buffered) {
      if (signal.aborted) return
      if (this.isWaiting(id)) continue
      this.status.state = 'syncing'
      this.status.phase = 'live'
      this.status.currentSession = id
      try {
        await this.flushLive(id, signal)
        if (!this.isWaiting(id)) this.clearRetry(id)
      } catch (error) {
        if (signal.aborted) return
        if (isGlobalError(error)) throw error
        this.markSessionFailure(id, error)
      }
      this.publishStatus()
    }
  }

  async processMetadata(signal) {
    const ids = [...this.metadataRefresh]
    for (const id of ids) {
      this.metadataRefresh.delete(id)
      if (signal.aborted) return
      if (this.isWaiting(id)) continue
      if (!this.state.getSession(id)) {
        this.targeted.add(id)
        continue
      }
      this.status.state = 'syncing'
      this.status.phase = 'metadata'
      this.status.currentSession = id
      try {
        await this.refreshMetadata(id, signal)
        if (!this.isWaiting(id)) this.clearRetry(id)
      } catch (error) {
        if (signal.aborted) return
        if (isGlobalError(error)) throw error
        this.logger?.warn?.(`[${this.loggerPrefix}] metadata refresh failed for ${id}`)
        this.retryMetadata(id, error)
      }
      this.publishStatus()
    }
  }

  async ensureCollection(signal) {
    if (this.collectionId) return this.collectionId
    const collection = await this.client.findCollection(this.collectionName, 'collector', signal)
    if (!collection?.id) {
      throw new ArchiveError('collection_missing',
        `The Alexish Archive collection "${this.collectionName}" is unavailable. Restart Alexish Archive after installing the updated version and grant the collector write access to this collection.`)
    }
    this.collectionId = collection.id
    return this.collectionId
  }

  /** List every DSH session and reconcile its complete history. */
  async scanAll({ signal } = {}) {
    await this.initialize()
    await this.ensureCollection(signal)
    this.status.state = 'syncing'
    this.status.phase = 'scan'
    let records
    try {
      records = await this.source.listSessions()
    } catch (error) {
      // A failed session listing leaves no targeted work behind. Re-arm the
      // full scan so the worker retries after its controlled backoff instead
      // of waiting forever for an unrelated wake-up.
      if (!signal?.aborted) this.fullScan = true
      throw error
    }
    const sessions = []
    for (const record of records) {
      const header = record?.header ?? record
      const id = String(header?.id ?? record?.id ?? '')
      if (id.length === 0) continue
      if (header?.origin) this.origins.set(id, header.origin)
      if (this.includeSubagents || header?.origin !== 'subagent') sessions.push(record)
    }
    this.status.scan = { total: sessions.length, done: 0, current: null }
    this.publishStatus()
    for (const record of sessions) {
      if (signal?.aborted) return this.getStatus()
      const id = String(record?.header?.id ?? record?.id ?? '')
      if (id.length === 0) continue
      this.status.scan.current = id
      this.status.currentSession = id
      if (!this.isWaiting(id)) {
        try {
          await this.syncSessionFromLog(id, signal)
          if (!this.isWaiting(id)) this.clearRetry(id)
        } catch (error) {
          if (signal?.aborted) return this.getStatus()
          if (isGlobalError(error)) throw error
          this.markSessionFailure(id, error)
        }
      }
      this.status.scan.done += 1
      this.publishStatus()
    }
    this.status.scan = null
    this.status.lastSuccessAt = new Date().toISOString()
    return this.getStatus()
  }

  dropBuffered(sessionId, cursor) {
    const buffer = this.live.get(sessionId)
    if (!buffer) return
    for (const sequence of buffer.keys()) if (sequence <= cursor) buffer.delete(sequence)
    if (buffer.size === 0) this.live.delete(sessionId)
  }

  /**
   * Read the complete log and reconcile it with the archive. The first attempt
   * sends one canonical history digest. A matching digest avoids transferring
   * history at all; a mismatch fetches a manifest and sends only missing
   * message versions, technical events and attachment bytes. Older archives
   * without the checkpoint routes fall back to the idempotent full replay.
   */
  async syncSessionFromLog(sessionId, signal) {
    const current = this.state.getSession(sessionId)
    const cursor = current?.lastSeq ?? -1
    const snapshot = await this.source.readSession(sessionId)
    if (snapshot?.header?.origin) this.origins.set(sessionId, snapshot.header.origin)
    if (!this.includeSubagents && snapshot?.header?.origin === 'subagent') {
      this.live.delete(sessionId)
      this.targeted.delete(sessionId)
      this.metadataRefresh.delete(sessionId)
      this.clearRetry(sessionId)
      return
    }
    const events = sortEvents(snapshot?.events ?? [])
    if (events.length === 0) {
      if ((this.live.get(sessionId)?.size ?? 0) > 0) this.deferSession(sessionId)
      else this.dropBuffered(sessionId, cursor)
      return
    }
    let titleSnapshot
    try {
      titleSnapshot = await this.source.readTitle(sessionId)
    } catch {
      titleSnapshot = null
    }
    const authoritative = authoritativeTitle(events, titleSnapshot)
    const model = inferModel(events)
    const metadata = {
      includeHeader: true,
      header: snapshot.header,
      title: chatTitle(events, titleSnapshot, sessionId),
      titleAuthoritative: authoritative !== null,
      model,
      createdAt: sessionCreatedAt(snapshot.header),
      refreshTitle: authoritative !== null,
      refreshModel: model !== null,
    }
    const entries = mapEntries(events)
    const maxSeq = entries.reduce(
      (value, entry) => entry.sequence === null ? value : Math.max(value, entry.sequence), -1)
    const history = historyManifest(entries, snapshot.header)
    if (this.checkpointSupported) {
      await this.ensureCollection(signal)
      let check = null
      try {
        check = await this.client.syncCheck(this.collectionId, {
          source: this.sourceName,
          account: this.account,
          id: sessionId,
          checkpoint: checkpointDigest(history),
          title: metadata.title,
          model: metadata.model,
          // Metadata is refreshed from the authoritative DSH log on every
          // reconciliation. The local in-memory cache cannot know that an
          // archive was restored to an older title or model.
          refreshTitle: metadata.refreshTitle,
          refreshModel: metadata.refreshModel,
        }, signal)
      } catch (error) {
        if (isMissingEndpoint(error)) this.checkpointSupported = false
        else throw error
      }
      if (this.checkpointSupported && check) {
        if (typeof check !== 'object' || typeof check.chatExists !== 'boolean' ||
            (check.chatExists && typeof check.matches !== 'boolean')) {
          throw new ArchiveError('invalid_response', 'Alexish Archive returned an invalid history checkpoint')
        }
        if (check.chatExists) {
          if (check.matches) {
            await this.advanceCursor(sessionId, maxSeq)
            this.rememberMetadata(sessionId, metadata)
            this.status.sent.sessions += 1
            this.status.lastSuccessAt = new Date().toISOString()
            return
          }
          let manifest = null
          try {
            manifest = await this.fetchManifest(sessionId, history, signal)
          } catch (error) {
            if (isMissingEndpoint(error)) this.checkpointSupported = false
            else throw error
          }
          if (this.checkpointSupported && manifest && manifest.chatExists !== false) {
            const subset = selectSubset(entries, manifest)
            const selectedMessageIds = new Set(subset.entries
              .filter(entry => entry.mapped?.kind === 'message')
              .map(entry => entry.mapped.message.id))
            let receipts = { ...(manifest.messages ?? {}) }
            if (subset.entries.length > 0 || subset.includeHeader) {
              const subsetMetadata = {
                ...metadata,
                includeHeader: subset.includeHeader,
                header: subset.includeHeader ? snapshot.header : null,
                refreshTitle: metadata.refreshTitle,
                refreshModel: metadata.refreshModel,
              }
              const packets = buildPackets(subset.entries, subsetMetadata, this.options)
              const sent = await this.sendPackets(sessionId, packets, subsetMetadata, signal)
              receipts = { ...receipts, ...(sent ?? {}) }
            }
            await this.uploadManifestAttachments(manifest, entries, selectedMessageIds, receipts, signal)
            await this.advanceCursor(sessionId, maxSeq)
            this.rememberMetadata(sessionId, metadata)
            this.status.sent.sessions += 1
            this.status.lastSuccessAt = new Date().toISOString()
            return
          }
        }
      }
    }
    const packets = buildPackets(entries, metadata, this.options)
    await this.sendPackets(sessionId, packets, metadata, signal)
    this.rememberMetadata(sessionId, metadata)
    this.status.sent.sessions += 1
    this.status.lastSuccessAt = new Date().toISOString()
  }

  async fetchManifest(sessionId, history, signal) {
    const messageChunks = chunk(history.messages, this.options.manifestMessagesPerRequest)
    const eventChunks = chunk(history.events, this.options.manifestEventsPerRequest)
    const attachmentChunks = chunk(history.attachments, this.options.manifestAttachmentsPerRequest)
    const request = async (part) => {
      const response = await this.client.syncManifest(this.collectionId, {
        source: this.sourceName,
        account: this.account,
        id: sessionId,
        ...part,
      }, signal)
      if (!response || typeof response !== 'object' || typeof response.chatExists !== 'boolean') {
        throw new ArchiveError('invalid_response', 'Alexish Archive returned an invalid sync manifest')
      }
      return response
    }
    if (messageChunks.length <= 1 && eventChunks.length <= 1 && attachmentChunks.length <= 1) {
      return await request({
        messages: history.messages,
        events: history.events.map(event => event.id),
        eventVersions: history.events,
        attachments: history.attachments,
      })
    }
    const merged = {
      chatExists: true,
      messages: {},
      missingMessages: [],
      missingHashes: {},
      missingEvents: [],
      missingAttachments: {},
    }
    const seenMessages = new Set()
    const seenEvents = new Set()
    const merge = (response) => {
      if (!response.chatExists) {
        merged.chatExists = false
        return
      }
      for (const [id, receipt] of Object.entries(response.messages ?? {})) merged.messages[id] = receipt
      for (const id of response.missingMessages ?? []) {
        if (seenMessages.has(id)) continue
        seenMessages.add(id)
        merged.missingMessages.push(id)
      }
      for (const [id, hashes] of Object.entries(response.missingHashes ?? {})) {
        const set = new Set(merged.missingHashes[id] ?? [])
        for (const hash of hashes ?? []) set.add(hash)
        merged.missingHashes[id] = [...set]
      }
      for (const id of response.missingEvents ?? []) {
        if (seenEvents.has(id)) continue
        seenEvents.add(id)
        merged.missingEvents.push(id)
      }
      for (const [id, ids] of Object.entries(response.missingAttachments ?? {})) {
        const set = new Set(merged.missingAttachments[id] ?? [])
        for (const attachment of ids ?? []) set.add(attachment)
        merged.missingAttachments[id] = [...set]
      }
    }
    for (const messages of messageChunks) {
      merge(await request({ messages, events: [], attachments: [] }))
    }
    for (const events of eventChunks) {
      merge(await request({
        messages: [], events: events.map(event => event.id), eventVersions: events, attachments: [],
      }))
    }
    for (const attachments of attachmentChunks) {
      merge(await request({ messages: [], events: [], attachments }))
    }
    return merged
  }

  async uploadManifestAttachments(manifest, entries, selectedMessageIds, receipts, signal) {
    const missing = manifest?.missingAttachments ?? {}
    const keys = new Set()
    for (const [messageId, ids] of Object.entries(missing)) {
      if (selectedMessageIds.has(messageId)) continue
      for (const id of ids ?? []) keys.add(`${messageId}\u0000${id}`)
    }
    if (keys.size === 0) return
    const uploads = []
    const seen = new Set()
    for (const entry of entries) {
      for (const upload of entry.mapped?.uploads ?? []) {
        const key = `${upload.messageId}\u0000${upload.id}`
        if (keys.has(key) && !seen.has(key)) {
          seen.add(key)
          uploads.push(upload)
        }
      }
    }
    if (uploads.length === 0) return
    await this.uploadAttachments({ messages: receipts }, uploads, signal)
  }

  async advanceCursor(sessionId, maxSeq) {
    if (Number.isFinite(maxSeq) && maxSeq > (this.state.getSession(sessionId)?.lastSeq ?? -1)) {
      await this.state.setSession(sessionId, maxSeq)
      this.dropBuffered(sessionId, maxSeq)
    }
  }

  rememberMetadata(sessionId, metadata) {
    this.metadata.set(sessionId, {
      title: metadata.title,
      titleAuthoritative: metadata.titleAuthoritative,
      model: metadata.model,
    })
  }

  async refreshMetadata(sessionId, signal) {
    const snapshot = await this.source.readSession(sessionId)
    if (!this.includeSubagents && snapshot?.header?.origin === 'subagent') return
    const events = sortEvents(snapshot?.events ?? [])
    let titleSnapshot
    try {
      titleSnapshot = await this.source.readTitle(sessionId)
    } catch {
      titleSnapshot = null
    }
    const authoritative = authoritativeTitle(events, titleSnapshot)
    const model = inferModel(events)
    const metadata = {
      title: chatTitle(events, titleSnapshot, sessionId),
      titleAuthoritative: authoritative !== null,
      model,
      createdAt: sessionCreatedAt(snapshot.header),
      refreshTitle: authoritative !== null,
      refreshModel: model !== null,
    }
    await this.ensureCollection(signal)
    const headerEvent = sessionHeaderEvent(snapshot.header)
    const chat = {
      source: this.sourceName,
      account: this.account,
      id: sessionId,
      title: metadata.title,
      url: null,
      model: metadata.model,
      messages: [],
      events: headerEvent ? [headerEvent] : [],
      createdAt: metadata.createdAt,
      refreshTitle: metadata.refreshTitle,
      refreshModel: metadata.refreshModel,
    }
    const receipt = await this.client.ingest(this.collectionId, chat, signal)
    if (!receipt || typeof receipt !== 'object') {
      throw new ArchiveError('invalid_response', 'Alexish Archive did not confirm chat metadata')
    }
    this.metadata.set(sessionId, {
      title: metadata.title,
      titleAuthoritative: metadata.titleAuthoritative,
      model: metadata.model,
    })
    this.status.sent.events += chat.events.length
    this.status.lastSuccessAt = new Date().toISOString()
  }

  async flushLive(sessionId, signal) {
    const buffer = this.live.get(sessionId)
    if (!buffer || buffer.size === 0) {
      this.live.delete(sessionId)
      return
    }
    if (!this.includeSubagents && this.origins.get(sessionId) === 'subagent') {
      this.live.delete(sessionId)
      this.metadataRefresh.delete(sessionId)
      this.clearRetry(sessionId)
      return
    }
    const record = this.state.getSession(sessionId)
    if (!record) {
      this.targeted.add(sessionId)
      return
    }
    const cursor = record.lastSeq
    const events = sortEvents([...buffer.values()].filter(event => Number(event.seq) > cursor))
    if (events.length === 0) {
      this.dropBuffered(sessionId, cursor)
      return
    }
    if (Number(events[0].seq) > cursor + 1) {
      this.deferSession(sessionId)
      return
    }
    const contiguous = []
    let expected = cursor + 1
    for (const event of events) {
      if (Number(event.seq) < expected) continue
      if (Number(event.seq) !== expected) break
      contiguous.push(event)
      expected += 1
    }
    if (contiguous.length === 0) {
      this.deferSession(sessionId)
      return
    }
    const metadata = {
      includeHeader: false, header: null, title: `${SOURCE} ${sessionId.slice(0, 8)}`, titleAuthoritative: false,
      model: null, createdAt: null, refreshTitle: false, refreshModel: false,
    }
    const packets = buildPackets(mapEntries(contiguous), metadata, this.options)
    await this.sendPackets(sessionId, packets, metadata, signal)
    this.status.sent.sessions += 1
  }

  async sendPackets(sessionId, packets, metadata, signal) {
    await this.ensureCollection(signal)
    const receipts = {}
    for (const packet of packets) {
      const chat = {
        source: this.sourceName,
        account: this.account,
        id: sessionId,
        title: metadata.title,
        url: null,
        model: metadata.model,
        messages: packet.messages,
        events: packet.events,
        createdAt: metadata.createdAt,
        refreshTitle: metadata.refreshTitle === true,
        refreshModel: metadata.refreshModel === true,
      }
      const receipt = await this.client.ingest(this.collectionId, chat, signal)
      if (receipt?.messages && typeof receipt.messages === 'object') {
        Object.assign(receipts, receipt.messages)
      }
      await this.uploadAttachments(receipt, pendingUploads(packet.uploads, receipt), signal)
      this.status.sent.messages += packet.messages.length
      this.status.sent.events += packet.events.length
      if (Number.isFinite(packet.maxSeq) && packet.maxSeq > (this.state.getSession(sessionId)?.lastSeq ?? -1)) {
        await this.state.setSession(sessionId, packet.maxSeq)
        this.dropBuffered(sessionId, packet.maxSeq)
      }
      this.status.lastSuccessAt = new Date().toISOString()
    }
    return receipts
  }

  async uploadAttachments(receipt, uploads, signal) {
    if (!uploads || uploads.length === 0) return
    if (!receipt || !receipt.messages || typeof receipt.messages !== 'object') {
      throw new ArchiveError('invalid_response', 'Alexish Archive did not return message receipts for attachments')
    }
    for (const upload of uploads) {
      const archiveMessageId = receipt.messages[upload.messageId]
      if (typeof archiveMessageId !== 'string' || archiveMessageId.length === 0) {
        throw new ArchiveError('invalid_response', 'Alexish Archive did not confirm a message that owns an attachment')
      }
      if (upload.kind === 'image') {
        let data
        try {
          data = await this.attachments.readImage(upload.ref, signal)
        } catch (error) {
          throw new ArchiveError('attachment_read', `Cannot read DSH image attachment ${upload.name}: ${error?.message ?? error}`)
        }
        await this.client.uploadBytes(archiveMessageId, upload.id, upload.name, upload.mime, data, signal)
      } else {
        let stream
        try {
          stream = this.attachments.readFileStream(upload.ref, signal)
        } catch (error) {
          throw new ArchiveError('attachment_read', `Cannot read DSH file attachment ${upload.name}: ${error?.message ?? error}`)
        }
        await this.client.uploadStream(archiveMessageId, upload.id, upload.name, upload.mime, stream, signal)
      }
      this.status.sent.attachments += 1
    }
  }

  getStatus() {
    this.publishStatus()
    return cloneStatus(this.status)
  }
}
