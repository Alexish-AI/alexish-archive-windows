import z from './vendor/schemastery/index.mjs'
import { promises as fs, watch as watchFileSystem } from 'node:fs'
import path from 'node:path'
import os from 'node:os'
import { createHash } from 'node:crypto'
import { ArchiveClient, ArchiveError, normalizeArchiveUrl } from './lib/archive-client.js'
import { StateStore } from './lib/state.js'
import { SyncEngine } from './lib/sync.js'
import { TokenStore } from './lib/token-store.js'
import { SOURCE, COLLECTION } from './lib/mapper.js'

export const name = 'alexish-archive-dsh'

export const inject = ['sessionQuery', 'attachments', 'credentials', 'connection']

export const Config = z.object({
  archiveUrl: z.string().default('').volatile(),
  archiveExecutable: z.string().default('').volatile(),
  account: z.string().default(SOURCE).volatile(),
  syncEnabled: z.boolean().default(true).volatile(),
  includeSubagents: z.boolean().default(true).volatile(),
  reconcileMinutes: z.number().default(360).volatile(),
})

const ENTRY_ID = 'alexish-archive'
const READ_REF = 'ALEXISH_ARCHIVE_DSH_READ_TOKEN'
const WRITE_REF = 'ALEXISH_ARCHIVE_DSH_WRITE_TOKEN'
const MCP_SERVER_NAME = 'alexish-archive'
const STATUS_PATH = '/api/alexish-archive/status'
const ACTION_PATH = '/api/alexish-archive/action'

function json(value, status = 200) {
  return new Response(JSON.stringify(value), {
    status,
    headers: { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store' },
  })
}

function failure(code, detail = null) {
  return { ok: false, error: { code, detail } }
}

function safeProfile(value) {
  return String(value || 'default').replace(/[^A-Za-z0-9._-]/g, '_').slice(0, 80) || 'default'
}

function clampReconcileMinutes(value) {
  const number = Number(value)
  if (!Number.isFinite(number)) return 360
  return Math.max(1, Math.min(10_080, Math.floor(number)))
}

function publicError(error) {
  if (error instanceof ArchiveError) {
    return { code: error.code, detail: [error.message, error.detail].filter(Boolean).join(': ') }
  }
  if (error?.name === 'TokenStoreError') {
    return { code: error.code, detail: [error.message, error.detail].filter(Boolean).join(': ') }
  }
  return { code: 'error', detail: error?.message ?? String(error) }
}

async function readJson(file) {
  try {
    return JSON.parse(await fs.readFile(file, 'utf8'))
  } catch {
    return null
  }
}

async function existsFile(file) {
  try {
    const stat = await fs.stat(file)
    return stat.isFile()
  } catch {
    return false
  }
}

async function health(url, signal) {
  try {
    const response = await fetch(`${url}/healthz`, { signal, cache: 'no-store' })
    return response.ok
  } catch {
    return false
  }
}

export class Manager {
  constructor(ctx, config, options = {}) {
    this.ctx = ctx
    this.config = config
    this.options = options
    this.logger = ctx.logger ?? console
    this.engine = null
    this.engineSignature = null
    this.engineError = null
    this.mcpDispose = null
    this.mcpSignature = null
    this.mcpError = null
    this.reconcileTimer = null
    this.reconcileChain = Promise.resolve()
    this.disposed = false
    this.started = false
    this.tokenStore = options.tokenStore ?? new TokenStore(this.tokenPath())
    this.clientFactory = options.clientFactory ?? (args => new ArchiveClient(args))
    this.healthCheck = options.healthCheck ?? health
    this.readJsonFile = options.readJson ?? readJson
    this.existsFile = options.existsFile ?? existsFile
    this.localAppData = options.localAppData
    this.tokens = { read: null, write: null }
    this.tokenError = null
    this.legacyWarning = null
    this.tokensLoaded = false
    this.tokensDirty = false
    this.tokenLoadPromise = null
    this.tokenQueue = Promise.resolve()
    this.tokenSyncChain = Promise.resolve()
    this.tokenWatcher = null
    this.tokenPollTimer = null
    this.tokenWatching = false
    this.tokenPollMs = options.tokenPollMs ?? 2000
  }

  readConfig() {
    return {
      archiveUrl: String(this.config.archiveUrl.get() ?? '').trim(),
      archiveExecutable: String(this.config.archiveExecutable.get() ?? '').trim(),
      account: String(this.config.account.get() ?? '').trim() || SOURCE,
      syncEnabled: Boolean(this.config.syncEnabled.get()),
      includeSubagents: Boolean(this.config.includeSubagents.get()),
      reconcileMinutes: clampReconcileMinutes(this.config.reconcileMinutes?.get?.()),
    }
  }

  profileName() {
    let fromContext = null
    try {
      fromContext = this.ctx.get?.('profileContext')?.name
    } catch {
      fromContext = null
    }
    if (typeof fromContext === 'string' && fromContext.length > 0) return fromContext
    const fromEnv = process.env.DSH_PROFILE?.trim()
    if (fromEnv) return fromEnv
    const fromDir = process.env.DSH_PROFILE_DIR?.trim()
    if (fromDir) return path.basename(fromDir)
    return 'default'
  }

  statePath() {
    const home = process.env.DSH_HOME?.trim() || path.join(os.homedir(), '.dsh')
    return path.join(home, 'state', 'alexish-archive', `${safeProfile(this.profileName())}.json`)
  }

  tokenPath() {
    const home = process.env.DSH_HOME?.trim() || path.join(os.homedir(), '.dsh')
    return path.join(home, 'state', 'alexish-archive', `tokens-${safeProfile(this.profileName())}.json`)
  }

  async legacyCredential(ref) {
    try {
      const value = await this.ctx.credentials?.resolve?.(ref)
      return typeof value?.value === 'string' && value.value.length > 0
        ? { value: value.value, source: typeof value.source === 'string' ? value.source : null }
        : null
    } catch {
      return null
    }
  }

  async unsetLegacy(ref) {
    let before = null
    try {
      before = await this.ctx.credentials?.describe?.(ref)
    } catch {
      before = null
    }
    if (before && before.configured === false) return { failed: false, remaining: false }
    try {
      if (typeof this.ctx.credentials?.unset !== 'function') {
        return before?.configured ? { failed: true, remaining: true } : { failed: false, remaining: false }
      }
      await this.ctx.credentials.unset(ref)
    } catch {
      return { failed: true, remaining: true }
    }
    let after = null
    try {
      after = await this.ctx.credentials?.describe?.(ref)
    } catch {
      after = null
    }
    if (after?.configured) {
      return { failed: false, remaining: true, source: typeof after.source === 'string' ? after.source : null }
    }
    return { failed: false, remaining: false }
  }

  async cleanupLegacy() {
    const [read, write] = await Promise.all([
      this.unsetLegacy(READ_REF),
      this.unsetLegacy(WRITE_REF),
    ])
    if (read.remaining || write.remaining) {
      const sources = [read.source, write.source].filter(Boolean)
      return {
        code: 'legacy_fallback_remaining',
        detail: sources.length > 0
          ? `An old DSH credential reference is still available from ${[...new Set(sources)].join(', ')}; this plugin no longer reads it.`
          : 'An old DSH credential reference is still available from an ambient source; this plugin no longer reads it.',
      }
    }
    if (read.failed || write.failed) {
      return {
        code: 'legacy_cleanup_failed',
        detail: 'The old DSH credential reference could not be removed. It is ignored by this plugin.',
      }
    }
    return null
  }

  tokenInfo() {
    return {
      read: { configured: Boolean(this.tokens.read), writable: this.tokenStore.supported },
      write: { configured: Boolean(this.tokens.write), writable: this.tokenStore.supported },
    }
  }

  async loadTokens() {
    if (this.tokenLoadPromise) return this.tokenLoadPromise
    this.tokenLoadPromise = this.loadTokensInner().finally(() => {
      this.tokenLoadPromise = null
    })
    return this.tokenLoadPromise
  }

  async loadTokensInner() {
    this.tokenError = null
    try {
      await this.tokenStore.load()
    } catch (error) {
      // A damaged secure file must never fall back to a plaintext or ambient
      // credential. The user can recover deliberately by entering a new token
      // in the settings page; that action backs up the damaged file first.
      this.tokens = { read: null, write: null }
      this.tokensLoaded = true
      this.tokensDirty = false
      this.legacyWarning = null
      this.tokenError = publicError(error)
      return
    }
    this.tokens = { read: this.tokenStore.get('read'), write: this.tokenStore.get('write') }
    this.tokensLoaded = true
    this.tokensDirty = false
    if (this.tokenStore.present) {
      // An existing secure file is authoritative for both token slots, even
      // when one slot is null. Null plus a revocation marker means the owner
      // removed that token; it must not be re-imported from DSH.
      this.legacyWarning = await this.cleanupLegacy()
      this.tokenError = this.legacyWarning
      return
    }
    // First run only: import tokens that the previous plugin stored in DSH's
    // own provider-managed file. Ambient environment and .env values are not
    // imported: they can outlive the token the user removed in the UI.
    const legacyRead = await this.legacyCredential(READ_REF)
    const legacyWrite = await this.legacyCredential(WRITE_REF)
    const migrated = {
      read: legacyRead?.source === 'file' ? legacyRead.value : null,
      write: legacyWrite?.source === 'file' ? legacyWrite.value : null,
    }
    try {
      await this.tokenStore.replace(migrated, {
        read: !migrated.read,
        write: !migrated.write,
      })
    } catch (error) {
      // The migration did not reach disk. Keep only the committed store state
      // (normally no tokens yet), never the unsaved candidate values.
      this.tokens = { read: this.tokenStore.get('read'), write: this.tokenStore.get('write') }
      this.tokensLoaded = true
      this.tokensDirty = false
      this.legacyWarning = null
      this.tokenError = publicError(error)
      return
    }
    this.tokens = { read: this.tokenStore.get('read'), write: this.tokenStore.get('write') }
    this.legacyWarning = await this.cleanupLegacy()
    this.tokenError = this.legacyWarning
  }

  /**
   * Cheaply re-read the shared secure file and publish a changed pair to this
   * instance. Runs on a single chain so the watcher, the poll timer, status
   * calls and per-request checks cannot interleave their snapshots. A changed
   * file schedules an immediate reconcile: the sync client is recreated and
   * the MCP registration is disposed and re-registered (or removed) with the
   * fresh read token. It never waits for reconcile here: a request provider
   * may be called from inside the engine that reconcile wants to stop.
   */
  refreshTokens({ force = false, notify = true } = {}) {
    const run = this.tokenSyncChain.then(() => this.refreshTokensInner({ force, notify }))
    this.tokenSyncChain = run.then(() => undefined, () => undefined)
    return run.catch(() => false)
  }

  async refreshTokensInner({ force, notify }) {
    const store = this.tokenStore
    if (!store || typeof store.refresh !== 'function') return false
    let result = null
    let failure = null
    try {
      result = await store.refresh({ force })
    } catch (error) {
      failure = error
    }
    const previous = this.tokens ?? { read: null, write: null }
    const next = failure
      ? { read: null, write: null }
      : { read: store.get('read') ?? null, write: store.get('write') ?? null }
    const changed = (next.read ?? null) !== (previous.read ?? null) ||
      (next.write ?? null) !== (previous.write ?? null)
    const readChanged = (next.read ?? null) !== (previous.read ?? null)
    if (failure || changed || result?.changed) {
      this.tokens = next
      this.tokensLoaded = true
      this.tokensDirty = false
      if (failure) {
        this.tokenError = publicError(failure)
      } else {
        this.tokenError = this.legacyWarning ?? null
      }
    }
    // The MCP child received the old read key in its environment. Withdraw
    // that registration immediately when the key changes; the scheduled
    // reconcile then mounts a fresh child with the new key (or leaves MCP
    // disabled when the read token was removed). Do not wait for the
    // reconcile chain, which may still be finishing another operation.
    if (readChanged && !this.disposed) this.dropMcpRegistration()
    if (changed && notify && !this.disposed) this.scheduleReconcile(0)
    return changed
  }

  dropMcpRegistration() {
    try {
      this.mcpDispose?.()
    } catch {
      // The manager (or this plugin's fiber) may already be disposing it.
    }
    this.mcpDispose = null
    this.mcpSignature = null
    this.mcpError = null
  }

  checkTokens() {
    if (this.disposed || !this.started) return Promise.resolve(false)
    return this.refreshTokens({ notify: true })
  }

  startTokenWatch() {
    if (this.tokenWatching || this.disposed) return
    this.tokenWatching = true
    const file = typeof this.tokenStore?.filePath === 'string' ? this.tokenStore.filePath : null
    if (file) {
      const directory = path.dirname(file)
      const base = path.basename(file)
      try {
        const watcher = watchFileSystem(directory, { persistent: false }, (event, filename) => {
          if (this.disposed) return
          if (filename && path.basename(String(filename)) !== base) return
          void this.checkTokens()
        })
        watcher.on?.('error', () => {})
        watcher.unref?.()
        this.tokenWatcher = watcher
      } catch {
        // The directory may not exist yet; polling below still observes the
        // file once another instance writes it.
        this.tokenWatcher = null
      }
    }
    const poll = Number(this.tokenPollMs)
    if (Number.isFinite(poll) && poll > 0) {
      this.tokenPollTimer = setInterval(() => { void this.checkTokens() }, poll)
      this.tokenPollTimer.unref?.()
    }
  }

  stopTokenWatch() {
    this.tokenWatching = false
    if (this.tokenPollTimer) {
      clearInterval(this.tokenPollTimer)
      this.tokenPollTimer = null
    }
    try {
      this.tokenWatcher?.close?.()
    } catch {
      // The watcher may already be closed.
    }
    this.tokenWatcher = null
  }

  /** Fresh token for one outgoing archive request, re-read immediately before it. */
  async acquireToken(which) {
    await this.refreshTokens({ notify: true })
    const token = this.tokens?.[which] ?? null
    if (typeof token !== 'string' || token.length === 0) {
      throw new ArchiveError('missing_token', 'The archive connection token is not configured')
    }
    return token
  }

  scheduleReconcile(delay = 150) {
    if (this.disposed) return
    if (this.reconcileTimer) return
    this.reconcileTimer = setTimeout(() => {
      this.reconcileTimer = null
      void this.reconcile().catch(error => {
        this.engineError = publicError(error)
        this.logger?.warn?.(`[${name}] reconcile failed: ${this.engineError.code}`)
      })
    }, delay)
    this.reconcileTimer.unref?.()
  }

  async start() {
    this.started = true
    await this.loadTokens()
    this.startTokenWatch()
    await this.reconcile()
  }

  async stop() {
    this.disposed = true
    this.stopTokenWatch()
    if (this.reconcileTimer) {
      clearTimeout(this.reconcileTimer)
      this.reconcileTimer = null
    }
    const engine = this.engine
    this.engine = null
    this.engineSignature = null
    if (engine) await engine.stop().catch(() => {})
    try {
      this.mcpDispose?.()
    } catch {
      // The manager may already be disposing its own fiber.
    }
    this.mcpDispose = null
    this.mcpSignature = null
  }

  reconcile() {
    this.reconcileChain = this.reconcileChain.then(() => this.reconcileOnce()).catch(error => {
      this.engineError = publicError(error)
      this.logger?.warn?.(`[${name}] reconcile failed: ${this.engineError.code}`)
    })
    return this.reconcileChain
  }

  async reconcileOnce() {
    if (this.disposed) return
    if (!this.tokensLoaded || this.tokensDirty) {
      await this.loadTokens()
      this.tokensDirty = false
    } else {
      await this.refreshTokens({ notify: false })
    }
    const config = this.readConfig()
    let normalizedUrl = null
    let blockingError = null
    if (config.archiveUrl.length > 0) {
      try {
        normalizedUrl = normalizeArchiveUrl(config.archiveUrl)
      } catch (error) {
        blockingError = publicError(error)
      }
    } else {
      blockingError = { code: 'missing_url', detail: null }
    }
    const writeToken = this.tokens.write
    if (!blockingError && !writeToken) blockingError = { code: 'missing_token', detail: null }
    if (!config.syncEnabled) blockingError = null
    this.engineError = blockingError
    const desired = config.syncEnabled && normalizedUrl && writeToken
      ? JSON.stringify({
          url: normalizedUrl,
          account: config.account,
          collection: COLLECTION,
          includeSubagents: config.includeSubagents,
          reconcileMinutes: config.reconcileMinutes,
          token: createHash('sha256').update(writeToken).digest('hex'),
        })
      : null
    if (desired !== this.engineSignature) {
      const previous = this.engine
      this.engine = null
      this.engineSignature = null
      if (previous) await previous.stop().catch(() => {})
      if (this.disposed) return
      if (desired) {
        const state = new StateStore(this.statePath())
        const tokenProvider = () => this.acquireToken('write')
        const client = this.clientFactory({
          url: normalizedUrl, token: writeToken, tokenProvider, collection: 'collector',
        })
        const targetKey = `${normalizedUrl}|${config.account}|${COLLECTION}`
        const engine = new SyncEngine({
          config: {
            account: config.account,
            collection: COLLECTION,
            includeSubagents: config.includeSubagents,
            targetKey,
            options: { reconcileIntervalMs: config.reconcileMinutes * 60_000 },
          },
          state,
          client,
          source: {
            listSessions: async () => await this.ctx.sessionQuery.listSessions(),
            readSession: async (id) => {
              const snapshot = await this.ctx.sessionQuery.readSession(id)
              return { header: snapshot.session, events: snapshot.events }
            },
            readTitle: async (id) => await this.ctx.sessionQuery.readTitle(id),
          },
          attachments: {
            readImage: async (ref, signal) => (await this.ctx.attachments.readImage(ref, signal)).data,
            readFileStream: (ref, signal) => this.ctx.attachments.readFileStream(ref, signal),
          },
          logger: this.logger,
          loggerPrefix: name,
        })
        this.engine = engine
        try {
          await engine.start()
          if (this.disposed) {
            this.engine = null
            await engine.stop().catch(() => {})
            return
          }
          this.engineSignature = desired
          this.engineError = null
        } catch (error) {
          this.engine = null
          this.engineError = publicError(error)
          await engine.stop().catch(() => {})
        }
      }
    }
    await this.reconcileMcp(config, normalizedUrl)
  }

  async reconcileMcp(config, normalizedUrl) {
    if (this.disposed) return
    let executableOk = false
    if (config.archiveExecutable.length > 0) executableOk = await this.existsFile(config.archiveExecutable)
    if (this.disposed) return
    const readToken = this.tokens.read
    const desired = normalizedUrl && executableOk && readToken
      ? JSON.stringify({
          url: normalizedUrl,
          executable: config.archiveExecutable,
          token: createHash('sha256').update(readToken).digest('hex'),
        })
      : null
    if (desired === this.mcpSignature) {
      if (!desired && normalizedUrl && executableOk && !readToken) {
        this.mcpError = { code: 'missing_read_token', detail: null }
      }
      return
    }
    try {
      this.mcpDispose?.()
    } catch {
      // The manager may already be disposing its own fiber.
    }
    this.mcpDispose = null
    this.mcpSignature = null
    this.mcpError = null
    if (!desired) {
      if (normalizedUrl && executableOk && !readToken) this.mcpError = { code: 'missing_read_token', detail: null }
      return
    }
    const manager = this.ctx.get('mcpManager')
    if (!manager || typeof manager.register !== 'function') {
      this.mcpError = { code: 'mcp_unavailable', detail: null }
      return
    }
    try {
      this.mcpDispose = manager.register(MCP_SERVER_NAME, {
        transport: 'stdio',
        command: config.archiveExecutable,
        args: ['--mcp'],
        env: {
          ALEXISH_ARCHIVE_URL: normalizedUrl,
          ALEXISH_ARCHIVE_TOKEN: readToken,
        },
        expandTemplates: false,
        toolLoading: 'on-demand',
      })
      this.mcpSignature = desired
      this.mcpError = null
    } catch (error) {
      this.mcpError = publicError(error)
      this.logger?.warn?.(`[${name}] MCP registration failed: ${this.mcpError.code}`)
    }
  }

  onSessionEvent(session, event) {
    if (this.disposed || !this.engine) return
    const id = session?.id ?? session?.header?.id
    if (typeof id !== 'string') return
    this.engine.notifyEvent(id, event, { origin: session?.header?.origin ?? session?.origin })
  }

  credentialsChanged() {
    this.tokensDirty = true
    this.scheduleReconcile()
  }

  configChanged() {
    this.scheduleReconcile()
  }

  mcpStatus() {
    const manager = this.ctx.get('mcpManager')
    if (!manager || typeof manager.list !== 'function') {
      return { available: false, registered: false, state: 'unavailable', toolCount: null, detail: null }
    }
    const entry = manager.list().find(item => item?.name === MCP_SERVER_NAME)
    if (!entry) {
      return {
        available: true, registered: false, state: 'not-registered', toolCount: null,
        detail: this.mcpError?.detail ?? this.mcpError?.code ?? null,
      }
    }
    const status = entry.status
    return {
      available: true,
      registered: Boolean(entry.configured),
      state: typeof status?.state === 'string' ? status.state : 'unknown',
      toolCount: typeof status?.toolCount === 'number' ? status.toolCount : null,
      detail: status?.lastError ?? status?.result?.cleanupError ?? null,
    }
  }

  async status() {
    if (!this.tokensLoaded || this.tokensDirty) {
      await this.loadTokens()
      this.tokensDirty = false
    } else {
      await this.refreshTokens({ notify: true })
    }
    const config = this.readConfig()
    const credentials = this.tokenInfo()
    let sync
    if (this.engine) {
      sync = this.engine.getStatus()
    } else {
      const lastError = this.engineError
      let state = 'not-configured'
      if (!config.syncEnabled) state = 'disabled'
      if (!lastError && config.syncEnabled && config.archiveUrl && credentials.write.configured) state = 'idle'
      const simplyUnconfigured = lastError?.code === 'missing_url' || lastError?.code === 'missing_token'
      sync = {
        state: state === 'disabled' ? 'disabled' : lastError && !simplyUnconfigured ? 'error' : state,
        phase: null,
        lastSuccessAt: null,
        lastError,
        pendingSessions: 0,
        scan: null,
        currentSession: null,
        sent: { sessions: 0, messages: 0, events: 0, attachments: 0 },
      }
    }
    return {
      ok: true,
      config: {
        archiveUrl: config.archiveUrl,
        archiveExecutable: config.archiveExecutable,
        account: config.account,
        syncEnabled: config.syncEnabled,
        includeSubagents: config.includeSubagents,
        reconcileMinutes: config.reconcileMinutes,
        collection: COLLECTION,
      },
      credentials,
      tokenStore: {
        protected: this.tokenStore.supported,
        error: this.tokenError,
      },
      sync,
      mcp: this.mcpStatus(),
    }
  }

  async detectArchive() {
    const local = this.localAppData ?? (process.env.LOCALAPPDATA?.trim() || path.join(os.homedir(), 'AppData', 'Local'))
    const config = this.readConfig()
    const candidates = new Set()
    const stateFile = path.join(local, 'Alexish AI', 'Archive-launch.json')
    const state = await this.readJsonFile(stateFile)
    const anchor = state?.anchor ?? state?.Anchor
    const aliases = state?.aliases ?? state?.Aliases
    if (typeof anchor === 'string' && anchor.length > 0) candidates.add(anchor)
    if (Array.isArray(aliases)) {
      for (const alias of aliases) if (typeof alias === 'string' && alias.length > 0) candidates.add(alias)
    }
    candidates.add(path.join(local, 'Alexish AI', 'Archive'))
    let fallbackUrl = null
    let url = null
    for (const root of candidates) {
      const instance = await this.readJsonFile(path.join(root, 'instance.json'))
      if (typeof instance?.url !== 'string') continue
      try {
        const normalized = normalizeArchiveUrl(instance.url)
        fallbackUrl ??= normalized
        if (await this.healthCheck(normalized, AbortSignal.timeout(1500))) {
          url = normalized
          break
        }
      } catch {
        // Ignore stale pointers and try the next candidate.
      }
    }
    if (!url) url = fallbackUrl
    let executable = null
    const exeCandidates = [
      config.archiveExecutable,
      path.join(local, 'Programs', 'Alexish AI', 'Archive', 'Alexish.Archive.exe'),
      path.join(local, 'Programs', 'Alexish Archive', 'Alexish.Archive.exe'),
    ]
    for (const candidate of exeCandidates) {
      if (typeof candidate === 'string' && candidate.length > 0 && await this.existsFile(candidate)) {
        executable = candidate
        break
      }
    }
    return { ok: true, url, executable }
  }

  async testConnection() {
    await this.refreshTokens({ notify: true })
    const config = this.readConfig()
    let normalizedUrl
    try {
      normalizedUrl = normalizeArchiveUrl(config.archiveUrl)
    } catch (error) {
      return failure('invalid_url', error.message)
    }
    const readToken = this.tokens.read
    const writeToken = this.tokens.write
    const result = {
      ok: true, url: { ok: true }, executable: { ok: false, detail: null },
      read: { configured: Boolean(readToken), ok: false, detail: null, collections: null },
      write: { configured: Boolean(writeToken), ok: false, detail: null, collectionFound: false },
      problems: [],
    }
    result.executable.ok = await this.existsFile(config.archiveExecutable)
    if (!result.executable.ok) {
      result.executable.detail = 'missing_executable'
      result.problems.push('missing_executable')
    }
    if (!writeToken) result.problems.push('missing_write_token')
    if (!readToken) result.problems.push('missing_read_token')
    if (writeToken) {
      try {
        const client = this.clientFactory({
          url: normalizedUrl, token: writeToken, tokenProvider: () => this.acquireToken('write'), collection: 'collector',
        })
        const collections = await client.listCollections('collector')
        result.write.ok = true
        result.write.collectionFound = collections.some(item => item?.name === COLLECTION)
        if (!result.write.collectionFound) {
          result.write.detail = { code: 'collection_missing', detail: null }
          result.problems.push('collection_missing')
        }
      } catch (error) {
        result.write.detail = publicError(error)
        result.problems.push('write_failed')
      }
    }
    if (readToken) {
      try {
        const client = this.clientFactory({
          url: normalizedUrl, token: readToken, tokenProvider: () => this.acquireToken('read'), collection: 'agent',
        })
        const collections = await client.listCollections('agent')
        result.read.ok = true
        result.read.collections = collections.length
      } catch (error) {
        result.read.detail = publicError(error)
        result.problems.push('read_failed')
      }
    }
    result.ok = result.problems.length === 0
    result.error = result.ok ? null : { code: result.problems[0], detail: null }
    return result
  }

  async setToken(which, token) {
    if (which !== 'read' && which !== 'write') return failure('unknown_token', null)
    if (typeof token !== 'string' || token.trim().length === 0) return failure('token_store_invalid', 'The token must not be empty')
    return this.enqueueToken(async () => {
      if (!this.tokensLoaded) await this.loadTokens()
      try {
        await this.tokenStore.set(which, token.trim())
        this.tokens = { read: this.tokenStore.get('read'), write: this.tokenStore.get('write') }
        this.tokensLoaded = true
        this.tokensDirty = false
        this.legacyWarning = await this.cleanupLegacy()
        this.tokenError = this.legacyWarning
        try {
          await this.reconcile()
        } catch (error) {
          this.engineError = publicError(error)
        }
        return { ok: true, warning: this.tokenError }
      } catch (error) {
        this.tokenError = publicError(error)
        return failure(this.tokenError.code, this.tokenError.detail)
      }
    })
  }

  /**
   * Save both token fields as one transaction. Empty fields mean "leave this
   * slot unchanged"; every provided field is validated before the single
   * locked persist. A failure leaves both previous values in memory and on
   * disk, so the settings form can never leave a half-saved pair.
   */
  async setTokens(values) {
    const source = values && typeof values === 'object' ? values : {}
    const updates = {}
    for (const key of ['read', 'write']) {
      const raw = source[key]
      if (raw === undefined || raw === null) continue
      if (typeof raw !== 'string') return failure('token_store_invalid', 'The token must not be empty')
      const value = raw.trim()
      if (value.length === 0) continue
      updates[key] = value
    }
    if (Object.keys(updates).length === 0) {
      return failure('token_store_invalid', 'The token must not be empty')
    }
    return this.enqueueToken(async () => {
      if (!this.tokensLoaded) await this.loadTokens()
      try {
        if (typeof this.tokenStore.setPair !== 'function') {
          throw new TokenStoreError('token_store_unsupported', 'Secure token storage does not support atomic pair updates')
        }
        await this.tokenStore.setPair(updates)
        this.tokens = { read: this.tokenStore.get('read'), write: this.tokenStore.get('write') }
        this.tokensLoaded = true
        this.tokensDirty = false
        this.legacyWarning = await this.cleanupLegacy()
        this.tokenError = this.legacyWarning
        try {
          await this.reconcile()
        } catch (error) {
          this.engineError = publicError(error)
        }
        return { ok: true, warning: this.tokenError }
      } catch (error) {
        this.tokenError = publicError(error)
        return failure(this.tokenError.code, this.tokenError.detail)
      }
    })
  }

  async unsetToken(which) {
    if (which !== 'read' && which !== 'write') return failure('unknown_token', null)
    return this.enqueueToken(async () => {
      if (!this.tokensLoaded) await this.loadTokens()
      try {
        await this.tokenStore.unset(which)
        this.tokens = { read: this.tokenStore.get('read'), write: this.tokenStore.get('write') }
        this.tokensLoaded = true
        this.tokensDirty = false
        this.legacyWarning = await this.cleanupLegacy()
        this.tokenError = this.legacyWarning
        try {
          await this.reconcile()
        } catch (error) {
          this.engineError = publicError(error)
        }
        return { ok: true, warning: this.tokenError }
      } catch (error) {
        this.tokenError = publicError(error)
        return failure(this.tokenError.code, this.tokenError.detail)
      }
    })
  }

  enqueueToken(operation) {
    const task = this.tokenQueue.then(operation)
    this.tokenQueue = task.then(() => undefined, () => undefined)
    return task
  }

  async action(action, payload = {}) {
    if (action === 'detect') return await this.detectArchive()
    if (action === 'test') return await this.testConnection()
    if (action === 'set-token') return await this.setToken(payload?.which, payload?.token)
    if (action === 'set-tokens') return await this.setTokens(payload?.tokens ?? payload)
    if (action === 'unset-token') return await this.unsetToken(payload?.which)
    if (action === 'sync') {
      await this.reconcile()
      if (!this.engine) {
        return failure(this.engineError?.code ?? 'not_configured', this.engineError?.detail ?? null)
      }
      this.engine.scanNow()
      return { ok: true, accepted: true }
    }
    return failure('unknown_action', null)
  }
}

export function apply(ctx, config) {
  const manager = new Manager(ctx, config)
  const connection = ctx.get('connection')
  ctx.effect(() => {
    void manager.start().catch(error => {
      manager.engineError = publicError(error)
      manager.logger?.warn?.(`[${name}] start failed: ${manager.engineError.code}`)
    })
    return () => manager.stop()
  }, 'alexish-archive: lifecycle')
  ctx.on('session/event', (session, event) => manager.onSessionEvent(session, event))
  ctx.on('loader/volatile-update', () => manager.configChanged())
  ctx.on('credentials/reference-updated', (ref) => {
    if (ref === READ_REF || ref === WRITE_REF) manager.credentialsChanged()
    else if (String(ref).startsWith('ALEXISH_ARCHIVE_DSH_')) manager.credentialsChanged()
  })
  if (connection?.fetch?.register) {
    ctx.effect(() => connection.fetch.register({
      path: STATUS_PATH,
      methods: ['GET'],
      requestBody: 'buffered',
      fetch: async () => {
        try {
          return json(await manager.status())
        } catch (error) {
          return json({ ok: false, error: publicError(error) }, 500)
        }
      },
    }), 'alexish-archive: status route')
    ctx.effect(() => connection.fetch.register({
      path: ACTION_PATH,
      methods: ['POST'],
      requestBody: 'buffered',
      fetch: async (request) => {
        let body
        try {
          body = await request.json()
        } catch {
          return json(failure('invalid_request'), 400)
        }
        const action = typeof body?.action === 'string' ? body.action : ''
        try {
          const result = await manager.action(action, body)
          return json(result, result?.ok ? 200 : 400)
        } catch (error) {
          return json(failure(publicError(error).code, publicError(error).detail), 500)
        }
      },
    }), 'alexish-archive: action route')
  }
}

export { ENTRY_ID, READ_REF, WRITE_REF }
