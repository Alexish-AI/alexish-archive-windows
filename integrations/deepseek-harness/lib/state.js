import { promises as fs } from 'node:fs'
import path from 'node:path'
import { randomBytes } from 'node:crypto'

export class StateError extends Error {
  constructor(code, message) {
    super(message)
    this.name = 'StateError'
    this.code = code
  }
}

const VERSION = 1

function emptyState(target = null) {
  return { version: VERSION, target, sessions: {} }
}

function normalize(raw) {
  if (!raw || typeof raw !== 'object' || raw.version !== VERSION || !raw.sessions || typeof raw.sessions !== 'object') {
    throw new StateError('state_invalid', 'Unsupported or malformed Alexish Archive sync state')
  }
  if (raw.target !== undefined && raw.target !== null && typeof raw.target !== 'string') {
    throw new StateError('state_invalid', 'Malformed target in Alexish Archive sync state')
  }
  const sessions = {}
  for (const [id, record] of Object.entries(raw.sessions)) {
    if (typeof id !== 'string' || id.length === 0 || !record || typeof record !== 'object') {
      throw new StateError('state_invalid', 'Malformed session record in Alexish Archive sync state')
    }
    const lastSeq = Number(record.lastSeq)
    if (!Number.isSafeInteger(lastSeq) || lastSeq < -1) {
      throw new StateError('state_invalid', 'Malformed session position in Alexish Archive sync state')
    }
    sessions[id] = {
      lastSeq,
      updatedAt: typeof record.updatedAt === 'string' ? record.updatedAt : null,
    }
  }
  return { version: VERSION, target: raw.target ?? null, sessions }
}

/** Durable per-Session cursors. The archive is idempotent; a repeated batch is safe. */
export class StateStore {
  constructor(filePath) {
    this.filePath = filePath
    this.state = emptyState()
    this.loaded = false
    this.saving = Promise.resolve()
  }

  async load() {
    try {
      const text = await fs.readFile(this.filePath, 'utf8')
      this.state = normalize(JSON.parse(text))
    } catch (error) {
      if (error?.code === 'ENOENT') {
        this.state = emptyState()
      } else if (error instanceof StateError) {
        throw error
      } else if (error instanceof SyntaxError) {
        throw new StateError('state_invalid', 'Alexish Archive sync state is not valid JSON')
      } else {
        throw error
      }
    }
    this.loaded = true
    return this.state
  }

  /**
   * Keep cursors only for the archive/account/collection that produced them.
   * Another target begins with an empty map; the archive ignores repeated IDs.
   */
  async ensureTarget(target) {
    if (typeof target !== 'string' || target.length === 0) throw new TypeError('target is required')
    if (this.state.target === target) return false
    this.state = emptyState(target)
    await this.save()
    return true
  }

  getSession(sessionId) {
    return this.state.sessions[sessionId]
  }

  sessions() {
    return Object.entries(this.state.sessions).map(([id, record]) => ({ id, ...record }))
  }

  /** Persist a new cursor for one session, then return the stored record. */
  async setSession(sessionId, lastSeq) {
    if (typeof sessionId !== 'string' || sessionId.length === 0) throw new TypeError('sessionId is required')
    if (!Number.isSafeInteger(lastSeq) || lastSeq < -1) throw new TypeError('lastSeq must be a safe integer')
    this.state.sessions[sessionId] = { lastSeq, updatedAt: new Date().toISOString() }
    await this.save()
    return this.state.sessions[sessionId]
  }

  /** Reset all cursors. Safe because the archive ignores already accepted events. */
  async reset() {
    this.state = emptyState(this.state.target)
    await this.save()
  }

  save() {
    const operation = this.saving.then(async () => {
      const directory = path.dirname(this.filePath)
      await fs.mkdir(directory, { recursive: true })
      const temporary = `${this.filePath}.tmp-${process.pid}-${randomBytes(6).toString('hex')}`
      const body = `${JSON.stringify(this.state, null, 2)}\n`
      try {
        await fs.writeFile(temporary, body, { encoding: 'utf8', mode: 0o600 })
        await fs.rename(temporary, this.filePath)
      } finally {
        await fs.rm(temporary, { force: true }).catch(() => {})
      }
    })
    this.saving = operation.catch(() => {})
    return operation
  }
}
