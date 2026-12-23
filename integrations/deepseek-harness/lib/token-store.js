import { promises as fs } from 'node:fs'
import path from 'node:path'
import { createHash, randomBytes } from 'node:crypto'
import { spawn } from 'node:child_process'

export class TokenStoreError extends Error {
  constructor(code, message, detail = null) {
    super(message)
    this.name = 'TokenStoreError'
    this.code = code
    this.detail = detail
  }
}

const VERSION = 2
const READABLE_VERSIONS = new Set([1, 2])
const DPAPI_ENTROPY = 'alexish-archive-dsh-token-v1'
const POWERSHELL_TIMEOUT_MS = 15_000
const LOCK_STALE_MS = 60_000
const LOCK_WAIT_MS = 30_000

function powershellScript(operation) {
  const action = operation === 'protect' ? 'Protect' : 'Unprotect'
  return [
    'Add-Type -AssemblyName System.Security;',
    '$text=[Console]::In.ReadToEnd().Trim();',
    '$bytes=[Convert]::FromBase64String($text);',
    `$entropy=[Text.Encoding]::UTF8.GetBytes('${DPAPI_ENTROPY}');`,
    `$out=[Security.Cryptography.ProtectedData]::${action}($bytes,$entropy,[Security.Cryptography.DataProtectionScope]::CurrentUser);`,
    '[Console]::Out.Write([Convert]::ToBase64String($out))',
  ].join(' ')
}

function runPowerShell(script, input, { platform = process.platform, spawnImpl = spawn } = {}) {
  if (platform !== 'win32') {
    return Promise.reject(new TokenStoreError(
      'token_store_unsupported',
      'Secure token storage is only available on Windows (DPAPI)',
    ))
  }
  return new Promise((resolve, reject) => {
    let child
    try {
      child = spawnImpl('powershell.exe', ['-NoLogo', '-NoProfile', '-NonInteractive', '-Command', script], {
        stdio: ['pipe', 'pipe', 'pipe'], windowsHide: true,
      })
    } catch (error) {
      reject(new TokenStoreError('token_store_unavailable', 'Windows PowerShell is unavailable', error?.message ?? String(error)))
      return
    }
    let stdout = ''
    let stderr = ''
    let settled = false
    const finish = (callback) => {
      if (settled) return
      settled = true
      clearTimeout(timer)
      callback()
    }
    const timer = setTimeout(() => {
      finish(() => {
        try { child.kill() } catch {}
        reject(new TokenStoreError('token_store_timeout', 'Windows DPAPI operation timed out'))
      })
    }, POWERSHELL_TIMEOUT_MS)
    timer.unref?.()
    child.stdout.setEncoding('utf8')
    child.stderr.setEncoding('utf8')
    child.stdout.on('data', chunk => { stdout += chunk })
    child.stderr.on('data', chunk => { stderr += chunk })
    child.on('error', error => finish(() => reject(new TokenStoreError(
      'token_store_unavailable', 'Windows PowerShell is unavailable', error?.message ?? String(error),
    ))))
    child.on('close', code => finish(() => {
      if (code !== 0) {
        reject(new TokenStoreError('token_store_failed', 'Windows DPAPI operation failed', stderr.trim().slice(0, 300)))
        return
      }
      resolve(stdout.trim())
    }))
    child.stdin.end(input)
  })
}

function normalizeTokens(raw) {
  if (!raw || typeof raw !== 'object' || !READABLE_VERSIONS.has(raw.version) || !raw.tokens || typeof raw.tokens !== 'object') {
    throw new TokenStoreError('token_store_invalid', 'The secure token file has an unsupported format')
  }
  const tokens = {}
  const revoked = {}
  for (const key of ['read', 'write']) {
    const value = raw.tokens[key]
    if (value !== undefined && value !== null && typeof value !== 'string') {
      throw new TokenStoreError('token_store_invalid', 'The secure token file contains an invalid value')
    }
    tokens[key] = typeof value === 'string' && value.length > 0 ? value : null
    const flag = raw.version === 2 && raw.revoked && typeof raw.revoked === 'object' ? raw.revoked[key] : false
    if (typeof flag !== 'boolean') {
      throw new TokenStoreError('token_store_invalid', 'The secure token file contains an invalid revocation marker')
    }
    revoked[key] = flag
  }
  return { tokens, revoked }
}

function emptyTokens() {
  return { read: null, write: null }
}

function emptyRevoked() {
  return { read: false, write: false }
}

function sleep(ms) {
  return new Promise(resolve => setTimeout(resolve, ms))
}

function revisionOf(text) {
  return createHash('sha256').update(text, 'utf8').digest('hex')
}

/**
 * Stores the two Alexish Archive tokens in a Windows DPAPI-protected file for
 * the current Windows user. DSH's default local credential file is plain YAML
 * on Windows; this keeps our own token values out of that file.
 *
 * Every mutation is a small transaction serialized by a lock file shared by
 * all TokenStore instances (including other processes). The latest on-disk
 * state is read under the lock, the new state is committed atomically, and
 * only then do the in-memory fields change. A failed write therefore leaves
 * both the disk and memory untouched for later operations.
 */
export class TokenStore {
  constructor(filePath, options = {}) {
    if (typeof filePath !== 'string' || filePath.length === 0) throw new TypeError('filePath is required')
    this.filePath = filePath
    this.platform = options.platform ?? process.platform
    this.spawnImpl = options.spawnImpl ?? spawn
    this.fs = options.fsImpl ?? fs
    this.lockStaleMs = options.lockStaleMs ?? LOCK_STALE_MS
    this.lockWaitMs = options.lockWaitMs ?? LOCK_WAIT_MS
    this.tokens = emptyTokens()
    this.revoked = emptyRevoked()
    this.loaded = false
    this.loadFailed = false
    this.present = false
    // Content revision of the encrypted envelope this instance last loaded,
    // committed or failed to decode. Used for cheap freshness checks: the
    // file is decrypted again only after its bytes actually changed.
    this.revision = null
    this.mutating = Promise.resolve()
  }

  get supported() {
    return this.platform === 'win32'
  }

  queue(operation) {
    const task = this.mutating.then(operation)
    this.mutating = task.then(() => undefined, () => undefined)
    return task
  }

  /**
   * Read the raw envelope without decrypting it. Its content revision is a
   * cheap cross-process change signal: every committed write produces a new
   * random DPAPI payload, so even an identical token pair gets a new revision.
   */
  async readEnvelope() {
    let raw
    try {
      raw = await this.fs.readFile(this.filePath)
    } catch (error) {
      if (error?.code === 'ENOENT') {
        return { exists: false, text: null, revision: null }
      }
      throw error
    }
    const text = Buffer.isBuffer(raw) ? raw.toString('utf8') : String(raw)
    return { exists: true, text, revision: revisionOf(text) }
  }

  async decodeEnvelope(text) {
    let envelope
    try {
      envelope = JSON.parse(text)
    } catch {
      throw new TokenStoreError('token_store_invalid', 'The secure token file is not valid JSON')
    }
    if (!envelope || !READABLE_VERSIONS.has(envelope.version) || envelope.protection !== 'dpapi-current-user' ||
        typeof envelope.payload !== 'string' || envelope.payload.length === 0) {
      throw new TokenStoreError('token_store_invalid', 'The secure token file has an unsupported format')
    }
    const plain = await runPowerShell(powershellScript('unprotect'), envelope.payload, {
      platform: this.platform, spawnImpl: this.spawnImpl,
    })
    let decoded
    try {
      decoded = JSON.parse(Buffer.from(plain, 'base64').toString('utf8'))
    } catch {
      throw new TokenStoreError('token_store_unreadable', 'The secure token file could not be decoded')
    }
    const normalized = normalizeTokens(decoded)
    return normalized
  }

  async readDisk() {
    const envelope = await this.readEnvelope()
    if (!envelope.exists) {
      return { exists: false, tokens: emptyTokens(), revoked: emptyRevoked(), revision: null }
    }
    try {
      const normalized = await this.decodeEnvelope(envelope.text)
      return { exists: true, tokens: normalized.tokens, revoked: normalized.revoked, revision: envelope.revision }
    } catch (error) {
      // Keep the observed revision so a damaged file is not decrypted again on
      // every freshness check; a repaired file has a different revision.
      if (error && typeof error === 'object') error.revision = envelope.revision
      throw error
    }
  }

  async load() {
    return this.queue(async () => {
      try {
        const state = await this.readDisk()
        this.tokens = state.tokens
        this.revoked = state.revoked
        this.present = state.exists
        this.loaded = true
        this.loadFailed = false
        this.revision = state.revision
        return this.tokens
      } catch (error) {
        this.tokens = emptyTokens()
        this.revoked = emptyRevoked()
        this.loaded = true
        this.loadFailed = true
        this.revision = error?.revision ?? undefined
        if (error instanceof TokenStoreError) throw error
        throw new TokenStoreError('token_store_unreadable', 'The secure token file could not be read', error?.message ?? String(error))
      }
    })
  }

  /**
   * Bring this instance up to date with the file. The raw envelope is read
   * every time, but DPAPI is invoked only when its revision differs from the
   * last snapshot. Serialized with this instance's writes. Throws a
   * TokenStoreError after failing closed (both slots become empty) when the
   * changed file is damaged or cannot be decrypted.
   */
  async refresh({ force = false } = {}) {
    return this.queue(async () => {
      let envelope
      try {
        envelope = await this.readEnvelope()
      } catch (error) {
        this.tokens = emptyTokens()
        this.revoked = emptyRevoked()
        this.loaded = true
        this.loadFailed = true
        this.revision = undefined
        throw error instanceof TokenStoreError
          ? error
          : new TokenStoreError('token_store_unreadable', 'The secure token file could not be read', error?.message ?? String(error))
      }
      if (!force && this.loaded && envelope.revision === this.revision) {
        return { changed: false, exists: this.present, tokens: { ...this.tokens }, revoked: { ...this.revoked } }
      }
      if (!envelope.exists) {
        this.tokens = emptyTokens()
        this.revoked = emptyRevoked()
        this.present = false
        this.loaded = true
        this.loadFailed = false
        this.revision = null
        return { changed: true, exists: false, tokens: { ...this.tokens }, revoked: { ...this.revoked } }
      }
      try {
        const normalized = await this.decodeEnvelope(envelope.text)
        this.tokens = normalized.tokens
        this.revoked = normalized.revoked
        this.present = true
        this.loaded = true
        this.loadFailed = false
        this.revision = envelope.revision
        return { changed: true, exists: true, tokens: { ...this.tokens }, revoked: { ...this.revoked } }
      } catch (error) {
        this.tokens = emptyTokens()
        this.revoked = emptyRevoked()
        this.present = true
        this.loaded = true
        this.loadFailed = true
        this.revision = envelope.revision
        throw error
      }
    })
  }

  get(which) {
    if (which !== 'read' && which !== 'write') throw new TypeError('which must be "read" or "write"')
    return this.tokens[which] ?? null
  }

  isRevoked(which) {
    if (which !== 'read' && which !== 'write') throw new TypeError('which must be "read" or "write"')
    return this.revoked[which] === true
  }

  info() {
    return {
      read: { configured: Boolean(this.tokens.read), revoked: this.revoked.read, writable: this.supported },
      write: { configured: Boolean(this.tokens.write), revoked: this.revoked.write, writable: this.supported },
    }
  }

  async withLock(operation) {
    const directory = path.dirname(this.filePath)
    await this.fs.mkdir(directory, { recursive: true })
    const lockPath = `${this.filePath}.lock`
    const deadline = Date.now() + this.lockWaitMs
    let held = false
    while (!held) {
      try {
        await this.fs.mkdir(lockPath)
        held = true
      } catch (error) {
        if (error?.code !== 'EEXIST') throw error
        let stale = false
        try {
          const stat = await this.fs.stat(lockPath)
          stale = Date.now() - stat.mtimeMs > this.lockStaleMs
        } catch {
          continue
        }
        if (stale) {
          await this.fs.rm(lockPath, { recursive: true, force: true }).catch(() => {})
          continue
        }
        if (Date.now() >= deadline) {
          throw new TokenStoreError('token_store_busy', 'The secure token file is busy in another process')
        }
        await sleep(5 + Math.floor(Math.random() * 15))
      }
    }
    try {
      return await operation()
    } finally {
      await this.fs.rm(lockPath, { recursive: true, force: true }).catch(() => {})
    }
  }

  /** Read the latest committed state while holding the cross-instance lock. */
  async readLockedState() {
    try {
      return { ...(await this.readDisk()), corrupt: false }
    } catch (error) {
      // Only a store that already observed a corrupted file may replace it
      // through an explicit set/unset. The damaged file is backed up below.
      if (this.loadFailed && error instanceof TokenStoreError) {
        return { exists: false, tokens: emptyTokens(), revoked: emptyRevoked(), corrupt: true }
      }
      throw error
    }
  }

  async persist(tokens, revoked, { backupCorrupt = false } = {}) {
    const directory = path.dirname(this.filePath)
    await this.fs.mkdir(directory, { recursive: true })
    if (backupCorrupt) {
      const backup = `${this.filePath}.corrupt-${Date.now()}`
      await this.fs.copyFile(this.filePath, backup).catch(() => {})
    }
    const inner = Buffer.from(`${JSON.stringify({ version: VERSION, tokens, revoked })}\n`, 'utf8').toString('base64')
    const payload = await runPowerShell(powershellScript('protect'), inner, {
      platform: this.platform, spawnImpl: this.spawnImpl,
    })
    if (!payload) throw new TokenStoreError('token_store_failed', 'Windows DPAPI returned no protected value')
    const envelope = `${JSON.stringify({
      version: VERSION, protection: 'dpapi-current-user', updatedAt: new Date().toISOString(), payload,
    }, null, 2)}\n`
    const temporary = `${this.filePath}.tmp-${process.pid}-${randomBytes(6).toString('hex')}`
    try {
      await this.fs.writeFile(temporary, envelope, { encoding: 'utf8', mode: 0o600 })
      // On Windows an atomic replace can briefly fail with EPERM/EACCES/EBUSY
      // while another process (a watcher, a scanner or a second plugin
      // instance reading its freshness probe) holds the old file open.
      // Retrying the same rename is safe: until it succeeds the old complete
      // file stays in place and the memory snapshot is not changed.
      for (let attempt = 0; ; attempt += 1) {
        try {
          await this.fs.rename(temporary, this.filePath)
          break
        } catch (error) {
          if (!['EPERM', 'EACCES', 'EBUSY'].includes(error?.code) || attempt >= 5) throw error
          await sleep(5 + attempt * 10 + Math.floor(Math.random() * 10))
        }
      }
    } finally {
      await this.fs.rm(temporary, { force: true }).catch(() => {})
    }
    return revisionOf(envelope)
  }

  commit(tokens, revoked, revision) {
    this.tokens = tokens
    this.revoked = revoked
    this.loaded = true
    this.loadFailed = false
    this.present = true
    this.revision = revision
  }

  mutate(apply) {
    return this.queue(() => this.withLock(async () => {
      const current = await this.readLockedState()
      const next = apply({
        tokens: { ...current.tokens },
        revoked: { ...current.revoked },
      })
      const revision = await this.persist(next.tokens, next.revoked, { backupCorrupt: current.corrupt })
      this.commit(next.tokens, next.revoked, revision)
    }))
  }

  set(which, token) {
    if (which !== 'read' && which !== 'write') throw new TypeError('which must be "read" or "write"')
    if (typeof token !== 'string' || token.trim().length === 0) {
      throw new TokenStoreError('token_store_invalid', 'The token must not be empty')
    }
    const value = token.trim()
    return this.mutate(state => {
      state.tokens[which] = value
      state.revoked[which] = false
      return state
    }).then(() => this.tokens[which])
  }

  /**
   * Set both slots in one lock and one atomic file replacement. Keys that are
   * omitted (or empty after trimming) are left exactly as they are; provided
   * keys clear their revocation marker. Any validation or write failure
   * leaves both disk and memory at the previous pair.
   */
  setPair(values) {
    if (!values || typeof values !== 'object') {
      throw new TokenStoreError('token_store_invalid', 'The token must not be empty')
    }
    const updates = {}
    for (const key of ['read', 'write']) {
      const raw = values[key]
      if (raw === undefined || raw === null) continue
      if (typeof raw !== 'string') {
        throw new TokenStoreError('token_store_invalid', 'The token must not be empty')
      }
      const value = raw.trim()
      if (value.length === 0) continue
      updates[key] = value
    }
    if (Object.keys(updates).length === 0) {
      throw new TokenStoreError('token_store_invalid', 'The token must not be empty')
    }
    return this.mutate(state => {
      for (const [key, value] of Object.entries(updates)) {
        state.tokens[key] = value
        state.revoked[key] = false
      }
      return state
    }).then(() => ({ read: this.tokens.read, write: this.tokens.write }))
  }

  /**
   * One-time import of legacy file credentials. It must never clobber a token
   * another process stored in the meantime and must never revive a token the
   * owner removed (a durable revocation marker wins over stale legacy data).
   */
  replace(tokens, revoked = {}) {
    const incoming = {
      read: typeof tokens?.read === 'string' && tokens.read.length > 0 ? tokens.read : null,
      write: typeof tokens?.write === 'string' && tokens.write.length > 0 ? tokens.write : null,
    }
    const incomingRevoked = {
      read: revoked?.read === true,
      write: revoked?.write === true,
    }
    return this.mutate(state => {
      for (const key of ['read', 'write']) {
        if (state.tokens[key] !== null) continue
        if (state.revoked[key]) continue
        if (incoming[key] !== null) {
          state.tokens[key] = incoming[key]
          state.revoked[key] = false
        } else if (incomingRevoked[key]) {
          state.revoked[key] = true
        }
      }
      return state
    }).then(() => this.get('read'))
  }

  unset(which) {
    if (which !== 'read' && which !== 'write') throw new TypeError('which must be "read" or "write"')
    return this.mutate(state => {
      state.tokens[which] = null
      state.revoked[which] = true
      return state
    })
  }

  /**
   * Compatibility helper. It re-reads the latest committed pair under the
   * shared lock instead of writing this instance's possibly stale memory, so
   * calling it can never resurrect a token another instance removed.
   */
  async save() {
    return this.queue(() => this.withLock(async () => {
      const current = await this.readLockedState()
      const revision = await this.persist(
        { ...current.tokens }, { ...current.revoked }, { backupCorrupt: current.corrupt },
      )
      this.commit({ ...current.tokens }, { ...current.revoked }, revision)
    }))
  }

  async remove() {
    return this.queue(() => this.withLock(async () => {
      await this.fs.rm(this.filePath, { force: true })
      this.tokens = emptyTokens()
      this.revoked = emptyRevoked()
      this.present = false
      this.loaded = true
      this.loadFailed = false
      this.revision = null
    }))
  }
}
