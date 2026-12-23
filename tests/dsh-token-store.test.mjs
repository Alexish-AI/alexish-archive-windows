import test from 'node:test'
import assert from 'node:assert/strict'
import { mkdtemp, rm } from 'node:fs/promises'
import * as fsPromises from 'node:fs/promises'
import { EventEmitter } from 'node:events'
import { Worker } from 'node:worker_threads'
import os from 'node:os'
import path from 'node:path'
import { TokenStore, TokenStoreError } from '../integrations/deepseek-harness/lib/token-store.js'
import { ArchiveClient, ArchiveError } from '../integrations/deepseek-harness/lib/archive-client.js'
import { Manager } from '../integrations/deepseek-harness/index.js'

function echoDpapiSpawn() {
  return () => {
    const child = new EventEmitter()
    child.stdout = new EventEmitter()
    child.stderr = new EventEmitter()
    child.stdout.setEncoding = () => {}
    child.stderr.setEncoding = () => {}
    child.kill = () => { queueMicrotask(() => child.emit('close', 1)) }
    child.stdin = {
      end(input) {
        queueMicrotask(() => {
          child.stdout.emit('data', String(input ?? ''))
          child.emit('close', 0)
        })
      },
    }
    return child
  }
}

function memoryTokenStore() {
  const state = { read: null, write: null }
  const revoked = { read: false, write: false }
  let exists = false
  return {
    supported: true,
    state,
    get present() { return exists },
    async load() { return { ...state } },
    get(which) { return state[which] ?? null },
    isRevoked(which) { return revoked[which] === true },
    async replace(tokens, markers = {}) {
      state.read = typeof tokens?.read === 'string' && tokens.read.length > 0 ? tokens.read : null
      state.write = typeof tokens?.write === 'string' && tokens.write.length > 0 ? tokens.write : null
      revoked.read = markers?.read === true
      revoked.write = markers?.write === true
      exists = true
    },
    async set(which, token) { state[which] = token; revoked[which] = false; exists = true },
    async unset(which) { state[which] = null; revoked[which] = true; exists = true },
    async setPair(values = {}) {
      for (const which of ['read', 'write']) {
        if (typeof values[which] !== 'string' || values[which].trim().length === 0) continue
        state[which] = values[which].trim()
        revoked[which] = false
      }
      exists = true
    },
  }
}

function managerContext({ mcpManager = null, listSessions = async () => [] } = {}) {
  return {
    logger: { warn() {} },
    credentials: {
      async resolve() { return undefined },
      async describe() { return { configured: false } },
      async unset() { return true },
    },
    sessionQuery: {
      listSessions,
      async readSession() { return { header: { id: 'late-session' }, events: [] } },
      async readTitle() { return undefined },
    },
    attachments: {
      async readImage() { return { data: Buffer.alloc(0) } },
      readFileStream() { return (async function* () {})() },
    },
    get(name) {
      if (name === 'mcpManager') return mcpManager
      return undefined
    },
  }
}

async function waitUntil(predicate, timeoutMs = 3000) {
  const started = Date.now()
  while (Date.now() - started < timeoutMs) {
    if (await predicate()) return true
    await new Promise(resolve => setTimeout(resolve, 10))
  }
  return false
}

async function withTempHome(root, run) {
  const previous = process.env.DSH_HOME
  process.env.DSH_HOME = root
  try {
    return await run()
  } finally {
    if (previous === undefined) delete process.env.DSH_HOME
    else process.env.DSH_HOME = previous
  }
}

function managerConfig() {
  const ref = value => ({ get: () => value })
  return {
    archiveUrl: ref('http://127.0.0.1:52800'),
    archiveExecutable: ref(''),
    account: ref('test-account'),
    syncEnabled: ref(false),
    includeSubagents: ref(true),
    reconcileMinutes: ref(60),
  }
}

test('a failed token commit leaves memory and later operations untouched', async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-token-failure-'))
  try {
    const file = path.join(root, 'tokens.json')
    let failRename = false
    const filesystem = new Proxy(fsPromises, {
      get(target, property) {
        if (property === 'rename') {
          return async (from, to) => {
            if (failRename && to === file) {
              failRename = false
              throw Object.assign(new Error('simulated disk full'), { code: 'ENOSPC' })
            }
            return await target.rename(from, to)
          }
        }
        const value = target[property]
        return typeof value === 'function' ? value.bind(target) : value
      },
    })
    const options = { platform: 'win32', spawnImpl: echoDpapiSpawn(), fsImpl: filesystem }
    const store = new TokenStore(file, options)
    await store.load()
    await store.set('read', 'committed-read')

    failRename = true
    await assert.rejects(() => store.set('write', 'uncommitted-write'), error => error?.code === 'ENOSPC')
    assert.equal(store.get('write'), null, 'memory did not accept the failed value')
    assert.equal(store.get('read'), 'committed-read')
    assert.equal(store.isRevoked('write'), false)

    // A later operation must build on the committed disk state only.
    await store.set('write', 'committed-write')
    const afterSet = new TokenStore(file, { platform: 'win32', spawnImpl: echoDpapiSpawn() })
    await afterSet.load()
    assert.equal(afterSet.get('read'), 'committed-read')
    assert.equal(afterSet.get('write'), 'committed-write')

    failRename = true
    await assert.rejects(() => store.unset('read'), error => error?.code === 'ENOSPC')
    assert.equal(store.get('read'), 'committed-read', 'failed removal is not visible in memory')
    assert.equal(store.isRevoked('read'), false, 'failed removal did not leave a tombstone')
    const afterUnset = new TokenStore(file, { platform: 'win32', spawnImpl: echoDpapiSpawn() })
    await afterUnset.load()
    assert.equal(afterUnset.get('read'), 'committed-read')
    assert.equal(afterUnset.isRevoked('read'), false)

    await store.unset('read')
    const final = new TokenStore(file, { platform: 'win32', spawnImpl: echoDpapiSpawn() })
    await final.load()
    assert.equal(final.get('read'), null)
    assert.equal(final.isRevoked('read'), true)
    assert.equal(final.get('write'), 'committed-write')
  } finally {
    await rm(root, { recursive: true, force: true })
  }
})

test('concurrent token store instances do not lose updates or revive removed tokens', async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-token-concurrent-'))
  try {
    const file = path.join(root, 'tokens.json')
    const options = { platform: 'win32', spawnImpl: echoDpapiSpawn() }
    const first = new TokenStore(file, options)
    const second = new TokenStore(file, options)
    await first.load()
    await first.replace({ read: 'old-read', write: 'old-write' }, {})
    await second.load()

    // second holds a stale snapshot containing old-read. first removes read
    // while second updates write. The old-read value must not come back.
    await Promise.all([
      first.unset('read'),
      second.set('write', 'new-write'),
    ])
    const afterFirst = new TokenStore(file, options)
    await afterFirst.load()
    assert.equal(afterFirst.get('read'), null)
    assert.equal(afterFirst.isRevoked('read'), true)
    assert.equal(afterFirst.get('write'), 'new-write')

    // A stale legacy migration cannot fill a slot the owner removed and does
    // not overwrite the token another process just stored.
    const migration = new TokenStore(file, options)
    await migration.replace({ read: 'legacy-read', write: 'legacy-write' }, {})
    const afterMigration = new TokenStore(file, options)
    await afterMigration.load()
    assert.equal(afterMigration.get('read'), null)
    assert.equal(afterMigration.isRevoked('read'), true)
    assert.equal(afterMigration.get('write'), 'new-write')

    const left = new TokenStore(file, options)
    const right = new TokenStore(file, options)
    await left.load()
    await right.load()
    await Promise.all([
      left.set('read', 'fresh-read'),
      right.set('write', 'fresh-write'),
    ])
    const final = new TokenStore(file, options)
    await final.load()
    assert.equal(final.get('read'), 'fresh-read')
    assert.equal(final.get('write'), 'fresh-write')
    assert.equal(final.isRevoked('read'), false)
  } finally {
    await rm(root, { recursive: true, force: true })
  }
})

test('a failed legacy migration does not publish uncommitted tokens and later writes still work', async () => {
  const ctx = {
    logger: { warn() {} },
    credentials: {
      async resolve(ref) {
        return ref === 'ALEXISH_ARCHIVE_DSH_READ_TOKEN'
          ? { value: 'legacy-read', source: 'file' }
          : undefined
      },
      async describe() { return { configured: false } },
      async unset() {},
    },
    get() { return undefined },
  }
  const tokens = memoryTokenStore()
  const replace = tokens.replace
  let failed = true
  tokens.replace = async (...args) => {
    if (failed) {
      failed = false
      throw new TokenStoreError('token_store_failed', 'simulated migration failure')
    }
    return await replace(...args)
  }
  const manager = new Manager(ctx, managerConfig(), { tokenStore: tokens })
  try {
    await manager.loadTokens()
    assert.deepEqual(manager.tokens, { read: null, write: null })
    assert.equal(manager.tokenError?.code, 'token_store_failed')
    assert.deepEqual(tokens.state, { read: null, write: null })
    const saved = await manager.setToken('write', 'new-write')
    assert.equal(saved.ok, true)
    assert.deepEqual(manager.tokens, { read: null, write: 'new-write' })
  } finally {
    await manager.stop()
  }
})

test('another store instance observes rotation, removal, repair and corruption through refresh', async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-token-refresh-'))
  try {
    const file = path.join(root, 'tokens.json')
    const options = { platform: 'win32', spawnImpl: echoDpapiSpawn() }
    const writer = new TokenStore(file, options)
    const reader = new TokenStore(file, options)
    await writer.load()
    await reader.load()

    await writer.setPair({ read: 'first-read', write: 'first-write' })
    let result = await reader.refresh()
    assert.equal(result.changed, true)
    assert.equal(result.exists, true)
    assert.equal(reader.get('read'), 'first-read')
    assert.equal(reader.get('write'), 'first-write')
    assert.equal(reader.isRevoked('read'), false)
    result = await reader.refresh()
    assert.equal(result.changed, false, 'an unchanged revision does not decrypt or report a change')

    await writer.setPair({ read: 'rotated-read' })
    assert.equal((await reader.refresh()).changed, true)
    assert.equal(reader.get('read'), 'rotated-read')
    assert.equal(reader.get('write'), 'first-write', 'the omitted slot is unchanged')

    await writer.unset('write')
    result = await reader.refresh()
    assert.equal(result.changed, true)
    assert.equal(reader.get('write'), null)
    assert.equal(reader.isRevoked('write'), true)
    assert.equal(reader.get('read'), 'rotated-read')

    await writer.remove()
    result = await reader.refresh()
    assert.equal(result.changed, true)
    assert.equal(result.exists, false)
    assert.equal(reader.present, false)
    assert.deepEqual({ read: reader.get('read'), write: reader.get('write') }, { read: null, write: null })

    await writer.setPair({ write: 'restored-write' })
    result = await reader.refresh()
    assert.equal(result.changed, true)
    assert.equal(reader.get('read'), null)
    assert.equal(reader.get('write'), 'restored-write')
    assert.equal(reader.isRevoked('write'), false)

    // A damaged file fails closed and is not retried until its bytes change.
    await fsPromises.writeFile(file, '{broken', 'utf8')
    await assert.rejects(() => reader.refresh(), error => error?.code === 'token_store_invalid')
    assert.equal(reader.get('read'), null)
    assert.equal(reader.get('write'), null)
    result = await reader.refresh()
    assert.equal(result.changed, false)
    assert.equal(reader.get('read'), null)

    // The writer noticed the damage on refresh, so its explicit new pair may
    // replace the damaged file (with a backup). The reader then recovers.
    await assert.rejects(() => writer.refresh(), error => error?.code === 'token_store_invalid')
    await writer.setPair({ read: 'repaired-read', write: 'repaired-write' })
    result = await reader.refresh()
    assert.equal(result.changed, true)
    assert.equal(reader.get('read'), 'repaired-read')
    assert.equal(reader.get('write'), 'repaired-write')
    assert.equal((await fsPromises.readdir(root)).some(name => name.includes('.corrupt-')), true)
  } finally {
    await rm(root, { recursive: true, force: true })
  }
})

test('saving the token pair is one atomic replacement and a failed write keeps both old values', async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-token-pair-'))
  try {
    const file = path.join(root, 'tokens.json')
    let failRename = false
    const filesystem = new Proxy(fsPromises, {
      get(target, property) {
        if (property === 'rename') {
          return async (from, to) => {
            if (failRename && to === file) {
              failRename = false
              throw Object.assign(new Error('simulated disk full'), { code: 'ENOSPC' })
            }
            return await target.rename(from, to)
          }
        }
        const value = target[property]
        return typeof value === 'function' ? value.bind(target) : value
      },
    })
    const options = { platform: 'win32', spawnImpl: echoDpapiSpawn(), fsImpl: filesystem }
    const store = new TokenStore(file, options)
    await store.load()
    await store.setPair({ read: 'old-read', write: 'old-write' })

    assert.throws(() => store.setPair({ read: 'x', write: 42 }), error => error?.code === 'token_store_invalid')
    assert.equal(store.get('read'), 'old-read')
    assert.equal(store.get('write'), 'old-write')

    failRename = true
    await assert.rejects(
      () => store.setPair({ read: 'new-read', write: 'new-write' }),
      error => error?.code === 'ENOSPC',
    )
    assert.equal(store.get('read'), 'old-read', 'failed pair save leaves the previous read token')
    assert.equal(store.get('write'), 'old-write', 'failed pair save leaves the previous write token')
    assert.equal(store.isRevoked('read'), false)
    assert.equal(store.isRevoked('write'), false)
    const afterFailure = new TokenStore(file, { platform: 'win32', spawnImpl: echoDpapiSpawn() })
    await afterFailure.load()
    assert.equal(afterFailure.get('read'), 'old-read')
    assert.equal(afterFailure.get('write'), 'old-write')

    const saved = await store.setPair({ read: 'new-read', write: 'new-write' })
    assert.deepEqual(saved, { read: 'new-read', write: 'new-write' })
    const afterSave = new TokenStore(file, { platform: 'win32', spawnImpl: echoDpapiSpawn() })
    await afterSave.load()
    assert.equal(afterSave.get('read'), 'new-read')
    assert.equal(afterSave.get('write'), 'new-write')
    assert.equal((await store.refresh()).changed, false, 'the committing instance already has the new revision')
  } finally {
    await rm(root, { recursive: true, force: true })
  }
})

test('ArchiveClient asks the provider before every request and never fetches with a revoked token', async () => {
  let token = 'first-token'
  const authorizations = []
  const fetchImpl = async (url, init) => {
    authorizations.push(init.headers.Authorization)
    return new Response('[]', { status: 200, headers: { 'content-type': 'application/json' } })
  }
  const client = new ArchiveClient({
    url: 'http://127.0.0.1:52800',
    token: 'first-token',
    collection: 'collector',
    fetchImpl,
    tokenProvider: async () => {
      if (!token) throw new ArchiveError('missing_token', 'The archive connection token is not configured')
      return token
    },
  })
  await client.listCollections('collector')
  token = 'second-token'
  await client.listCollections('collector')
  token = null
  await assert.rejects(() => client.listCollections('collector'), error => error?.code === 'missing_token')
  assert.deepEqual(authorizations, ['Bearer first-token', 'Bearer second-token'])
})

test('one working Manager instance stops using a write token another instance revokes and picks up its rotation', async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-token-manager-write-'))
  const options = { platform: 'win32', spawnImpl: echoDpapiSpawn() }
  const file = path.join(root, 'tokens.json')
  let first
  let second
  try {
    await withTempHome(root, async () => {
      const seed = new TokenStore(file, options)
      await seed.load()
      await seed.setPair({ read: 'read-token', write: 'write-old' })

      const requests = []
      const fetchImpl = async (url, init = {}) => {
        const pathname = new URL(url).pathname
        requests.push({ path: pathname, auth: init.headers?.Authorization ?? null })
        if (pathname === '/api/collector/collections') {
          return new Response(JSON.stringify([{ id: 'collection-one', name: 'DeepSeek Harness' }]), {
            status: 200, headers: { 'content-type': 'application/json' },
          })
        }
        return new Response(JSON.stringify({ chatExists: true, matches: true }), {
          status: 200, headers: { 'content-type': 'application/json' },
        })
      }
      const createdClients = []
      const clientFactory = (args) => {
        const client = new ArchiveClient({ ...args, fetchImpl })
        createdClients.push(client)
        return client
      }
      const writeConfig = managerConfig()
      writeConfig.syncEnabled = { get: () => true }
      writeConfig.archiveExecutable = { get: () => '' }
      const idleConfig = managerConfig()
      idleConfig.syncEnabled = { get: () => false }

      first = new Manager(managerContext(), writeConfig, {
        tokenStore: new TokenStore(file, options),
        clientFactory,
        tokenPollMs: 25,
      })
      second = new Manager(managerContext(), idleConfig, {
        tokenStore: new TokenStore(file, options),
        tokenPollMs: 25,
      })
      await first.start()
      await second.start()
      assert.equal(await waitUntil(() => requests.some(request => request.auth === 'Bearer write-old')), true)
      assert.equal(first.tokens.write, 'write-old')
      const staleClient = createdClients.find(client => client.collectionRole === 'collector')
      assert.ok(staleClient, 'the working engine has an archive client')

      // The other running instance removes the write token.
      const removed = await second.unsetToken('write')
      assert.equal(removed.ok, true, `unset-token failed: ${JSON.stringify(removed)}`)
      const requestsAtRemoval = requests.length

      // Before any watcher or poll has to run, the stale client revalidates
      // against the shared file and refuses to fetch with the removed token.
      await assert.rejects(() => staleClient.listCollections('collector'), error => error?.code === 'missing_token')
      assert.equal(requests.length, requestsAtRemoval, 'no HTTP request was attempted with the removed token')
      if (first.engine) {
        first.engine.notifyEvent('late-session', {
          seq: 0, type: 'user/message', time: 1700000000000,
          data: { id: 'late-message', role: 'user', source: { kind: 'user' }, content: [{ type: 'text', text: 'late' }] },
        })
      }
      const syncAfterRemoval = await first.action('sync')
      assert.equal(syncAfterRemoval.ok, false)
      assert.equal(await waitUntil(() => first.engine === null && first.tokens.write === null), true)
      assert.equal(
        requests.slice(requestsAtRemoval).some(request => request.auth === 'Bearer write-old'),
        false,
        'the stale instance never sends another request with the revoked write key',
      )

      // Rotation by the other instance brings this engine back with the new key.
      const beforeRotationRequests = requests.length
      const rotated = await second.setToken('write', 'write-new')
      assert.equal(rotated.ok, true)
      assert.equal(await waitUntil(() => first.tokens.write === 'write-new' && first.engine !== null), true)
      const syncAfterRotation = await first.action('sync')
      assert.equal(syncAfterRotation.ok, true)
      assert.equal(
        await waitUntil(() => requests.slice(beforeRotationRequests).some(request => request.auth === 'Bearer write-new')),
        true,
      )
      assert.equal(
        requests.slice(requestsAtRemoval).some(request => request.auth === 'Bearer write-old'),
        false,
      )
    })
  } finally {
    await first?.stop()
    await second?.stop()
    await rm(root, { recursive: true, force: true })
  }
})

test('a read token rotated or removed by another Manager restarts then disables its MCP registration', async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-token-manager-read-'))
  const options = { platform: 'win32', spawnImpl: echoDpapiSpawn() }
  const file = path.join(root, 'tokens.json')
  let first
  let second
  try {
    await withTempHome(root, async () => {
      const seed = new TokenStore(file, options)
      await seed.load()
      await seed.setPair({ read: 'read-old', write: 'write-secret' })
      const firstEvents = []
      const secondEvents = []
      const fakeMcp = (events) => ({
        register(name, entry) {
          events.push(['register', entry.env.ALEXISH_ARCHIVE_TOKEN, name])
          return () => { events.push(['dispose', entry.env.ALEXISH_ARCHIVE_TOKEN, name]) }
        },
        list() { return [] },
      })
      const config = managerConfig()
      config.archiveExecutable = { get: () => process.execPath }
      config.syncEnabled = { get: () => false }

      first = new Manager(managerContext({ mcpManager: fakeMcp(firstEvents) }), config, {
        tokenStore: new TokenStore(file, options),
        tokenPollMs: 25,
      })
      second = new Manager(managerContext({ mcpManager: fakeMcp(secondEvents) }), config, {
        tokenStore: new TokenStore(file, options),
        tokenPollMs: 25,
      })
      await first.start()
      await second.start()
      assert.deepEqual(firstEvents, [['register', 'read-old', 'alexish-archive']])
      assert.deepEqual(secondEvents, [['register', 'read-old', 'alexish-archive']])

      const rotated = await second.setToken('read', 'read-new')
      assert.equal(rotated.ok, true)
      assert.equal(await waitUntil(() => firstEvents.length === 3), true)
      assert.deepEqual(firstEvents, [
        ['register', 'read-old', 'alexish-archive'],
        ['dispose', 'read-old', 'alexish-archive'],
        ['register', 'read-new', 'alexish-archive'],
      ])
      assert.equal(first.tokens.read, 'read-new')
      assert.equal(first.mcpError, null)

      const removed = await second.unsetToken('read')
      assert.equal(removed.ok, true)
      assert.equal(await waitUntil(() => firstEvents.length === 4 && first.mcpError?.code === 'missing_read_token'), true)
      assert.deepEqual(firstEvents.at(-1), ['dispose', 'read-new', 'alexish-archive'])
      assert.equal(first.tokens.read, null)
      assert.equal(first.mcpError?.code, 'missing_read_token')
      // Let a few poll intervals pass: no new child may be registered without a read token.
      await new Promise(resolve => setTimeout(resolve, 80))
      assert.equal(firstEvents.length, 4)
      assert.equal(firstEvents.some(event => event[0] === 'register' && event[1] === 'write-secret'), false)
    })
  } finally {
    await first?.stop()
    await second?.stop()
    await rm(root, { recursive: true, force: true })
  }
})

test('Manager saves both token fields in one action and keeps both old values when the write fails', async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-token-manager-pair-'))
  const file = path.join(root, 'tokens.json')
  let failRename = false
  let manager
  const filesystem = new Proxy(fsPromises, {
    get(target, property) {
      if (property === 'rename') {
        return async (from, to) => {
          if (failRename && to === file) {
            failRename = false
            throw Object.assign(new Error('simulated disk full'), { code: 'ENOSPC' })
          }
          return await target.rename(from, to)
        }
      }
      const value = target[property]
      return typeof value === 'function' ? value.bind(target) : value
    },
  })
  const options = { platform: 'win32', spawnImpl: echoDpapiSpawn(), fsImpl: filesystem }
  try {
    await withTempHome(root, async () => {
      manager = new Manager(managerContext(), managerConfig(), {
        tokenStore: new TokenStore(file, options),
        tokenPollMs: 25,
      })
      await manager.start()
      const initial = await manager.action('set-tokens', { read: 'old-read', write: 'old-write' })
      assert.equal(initial.ok, true)
      assert.deepEqual(manager.tokens, { read: 'old-read', write: 'old-write' })

      failRename = true
      const failed = await manager.action('set-tokens', { read: 'new-read', write: 'new-write' })
      assert.equal(failed.ok, false)
      assert.match(failed.error.detail ?? '', /simulated disk full/)
      assert.deepEqual(manager.tokens, { read: 'old-read', write: 'old-write' })
      const afterFailure = new TokenStore(file, { platform: 'win32', spawnImpl: echoDpapiSpawn() })
      await afterFailure.load()
      assert.equal(afterFailure.get('read'), 'old-read')
      assert.equal(afterFailure.get('write'), 'old-write')

      const partial = await manager.setTokens({ read: 'final-read' })
      assert.equal(partial.ok, true)
      assert.deepEqual(manager.tokens, { read: 'final-read', write: 'old-write' })
      await manager.unsetToken('write')
      assert.deepEqual(manager.tokens, { read: 'final-read', write: null })
      await manager.stop()
      manager = null

      // A fresh process (new TokenStore and Manager) reads the committed pair
      // and the revocation marker from disk instead of any in-memory snapshot.
      const restarted = new Manager(managerContext(), managerConfig(), {
        tokenStore: new TokenStore(file, { platform: 'win32', spawnImpl: echoDpapiSpawn() }),
        tokenPollMs: 25,
      })
      try {
        await restarted.start()
        assert.deepEqual(restarted.tokens, { read: 'final-read', write: null })
        assert.equal(restarted.tokenStore.isRevoked('write'), true)
      } finally {
        await restarted.stop()
      }
    })
  } finally {
    await manager?.stop()
    await rm(root, { recursive: true, force: true })
  }
})

test('a separate worker thread rotating and removing tokens is observed by a running Manager', async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-token-worker-'))
  const file = path.join(root, 'tokens.json')
  const options = { platform: 'win32', spawnImpl: echoDpapiSpawn() }
  let manager
  let worker
  try {
    await withTempHome(root, async () => {
      const seed = new TokenStore(file, options)
      await seed.load()
      await seed.setPair({ read: 'worker-old-read', write: 'worker-old-write' })
      const events = []
      const mcpManager = {
        register(name, entry) {
          const token = entry.env.ALEXISH_ARCHIVE_TOKEN
          events.push(['register', token])
          return () => { events.push(['dispose', token]) }
        },
        list() { return [] },
      }
      const config = managerConfig()
      config.archiveExecutable = { get: () => process.execPath }
      config.syncEnabled = { get: () => false }
      manager = new Manager(managerContext({ mcpManager }), config, {
        tokenStore: new TokenStore(file, options),
        tokenPollMs: 25,
      })
      await manager.start()
      assert.deepEqual(events, [['register', 'worker-old-read']])

      const workerCode = [
        "const { parentPort, workerData } = require('node:worker_threads');",
        "const { EventEmitter } = require('node:events');",
        "(async () => {",
        "  const { TokenStore } = await import(workerData.module)",
        "  const echo = () => {",
        "    const child = new EventEmitter()",
        "    child.stdout = new EventEmitter(); child.stderr = new EventEmitter()",
        "    child.stdout.setEncoding = () => {}; child.stderr.setEncoding = () => {}",
        "    child.kill = () => {}",
        "    child.stdin = { end(input) { queueMicrotask(() => { child.stdout.emit('data', String(input ?? '')); child.emit('close', 0) }) } }",
        "    return child",
        "  }",
        "  const store = new TokenStore(workerData.file, { platform: 'win32', spawnImpl: echo })",
        "  await store.load()",
        "  parentPort.on('message', async (message) => {",
        "    try {",
        "      if (message.op === 'setPair') await store.setPair(message.values)",
        "      else if (message.op === 'unset') await store.unset(message.which)",
        "      else if (message.op === 'refresh') await store.refresh()",
        "      parentPort.postMessage({",
        "        id: message.id,",
        "        tokens: { read: store.get('read'), write: store.get('write') },",
        "        revoked: { read: store.isRevoked('read'), write: store.isRevoked('write') },",
        "        present: store.present,",
        "      })",
        "    } catch (error) {",
        "      parentPort.postMessage({ id: message.id, error: error?.message ?? String(error), code: error?.code ?? null })",
        "    }",
        "  })",
        "  parentPort.postMessage({ ready: true })",
        "})().catch(error => parentPort.postMessage({ fatal: String(error?.stack ?? error) }))",
      ].join('\n')
      const moduleUrl = new URL('../integrations/deepseek-harness/lib/token-store.js', import.meta.url).href
      worker = new Worker(workerCode, { eval: true, workerData: { module: moduleUrl, file } })
      const pending = new Map()
      let nextId = 0
      let readyResolve
      const ready = new Promise((resolve, reject) => { readyResolve = resolve; readyResolve.reject = reject })
      worker.on('message', message => {
        if (message.fatal) {
          readyResolve.reject(new Error(message.fatal))
          for (const waiter of pending.values()) waiter.reject(new Error(message.fatal))
          pending.clear()
          return
        }
        if (message.ready) {
          readyResolve()
          return
        }
        const waiter = pending.get(message.id)
        if (!waiter) return
        pending.delete(message.id)
        waiter.resolve(message)
      })
      worker.on('error', error => readyResolve.reject(error))
      const call = (op, payload = {}) => new Promise((resolve, reject) => {
        const id = ++nextId
        pending.set(id, { resolve, reject })
        worker.postMessage({ id, op, ...payload })
        setTimeout(() => {
          if (pending.delete(id)) reject(new Error(`worker operation ${op} timed out`))
        }, 5000).unref?.()
      })
      await ready

      // Rotation by the other thread (a separate module instance and file
      // descriptor) restarts the Manager's MCP registration with the new key.
      const rotated = await call('setPair', { values: { read: 'worker-new-read' } })
      assert.equal(rotated.error, undefined)
      assert.equal(rotated.tokens.write, 'worker-old-write')
      assert.equal(await waitUntil(() => manager.tokens.read === 'worker-new-read'), true)
      assert.equal(await waitUntil(() => events.length === 3), true)
      assert.deepEqual(events, [
        ['register', 'worker-old-read'],
        ['dispose', 'worker-old-read'],
        ['register', 'worker-new-read'],
      ])

      // A revocation made by the Manager is seen by the other thread on its
      // next freshness refresh, including the durable revocation marker.
      const removed = await manager.unsetToken('write')
      assert.equal(removed.ok, true)
      const observed = await call('refresh')
      assert.equal(observed.tokens.read, 'worker-new-read')
      assert.equal(observed.tokens.write, null)
      assert.equal(observed.revoked.write, true)

      const workerRemoved = await call('unset', { which: 'read' })
      assert.equal(workerRemoved.error, undefined)
      assert.equal(workerRemoved.tokens.read, null)
      assert.equal(workerRemoved.revoked.read, true)
      assert.equal(await waitUntil(() => manager.tokens.read === null && events.length === 4), true)
      assert.deepEqual(events.at(-1), ['dispose', 'worker-new-read'])
    })
  } finally {
    await worker?.terminate().catch?.(() => {})
    await manager?.stop()
    await rm(root, { recursive: true, force: true })
  }
})
