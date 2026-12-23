import test from 'node:test'
import assert from 'node:assert/strict'
import { mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { createServer } from 'node:http'
import os from 'node:os'
import path from 'node:path'
import {
  mapEvent, chatTitle, inferModel, sessionCreatedAt, authoritativeTitle,
} from '../integrations/deepseek-harness/lib/mapper.js'
import {
  ArchiveClient, ArchiveError, normalizeArchiveUrl, deterministicUploadId,
} from '../integrations/deepseek-harness/lib/archive-client.js'
import { StateStore } from '../integrations/deepseek-harness/lib/state.js'
import { SyncEngine } from '../integrations/deepseek-harness/lib/sync.js'
import { TokenStore } from '../integrations/deepseek-harness/lib/token-store.js'
import {
  checkpointDigest, messageVersionHash, eventVersionHash,
} from '../integrations/deepseek-harness/lib/checkpoint.js'
import { Manager } from '../integrations/deepseek-harness/index.js'

const HEADER = { id: 'session-one', createdAt: 1700000000000, cwd: 'C:\\work', agentPreset: 'standard' }
const USER = {
  type: 'user/message', seq: 0, time: 1700000000000,
  data: {
    id: 'msg-user', role: 'user', source: { kind: 'user' },
    content: [
      { type: 'text', text: 'Find the horizon marker' },
      { type: 'image', attachment: { attachmentId: 'image-one', mediaType: 'image/png', bytes: 12, width: 2, height: 2, name: 'diagram.png' } },
    ],
  },
}
const ASSISTANT = {
  type: 'assistant/message', seq: 1, time: 1700000001000,
  data: {
    turn: 1, step: 1, stream: [],
    message: {
      id: 'msg-assistant', role: 'assistant', source: { kind: 'model', provider: 'deepseek', model: 'deepseek-chat' },
      content: [{ type: 'reasoning', text: 'Check the archive' }, { type: 'text', text: 'The answer is in the archive.' }],
    },
  },
}
const TOOL_CALL = {
  type: 'tool/call', seq: 2, time: 1700000002000,
  data: { turn: 1, step: 1, callId: 'call-one', name: 'read', arguments: '{"path":"a.txt"}' },
}

function session(events = [USER, ASSISTANT, TOOL_CALL], header = HEADER) {
  return { id: header.id, header, events, title: 'Archive test session' }
}

class FakeArchive {
  constructor() {
    this.collections = [{ id: 'collection-one', name: 'DeepSeek Harness' }]
    this.chats = new Map()
    this.ingestCalls = []
    this.uploads = []
    this.uploaded = new Set()
    this.messageChats = new Map()
    this.failNextIngest = false
    this.failNextUpload = false
  }

  async findCollection(name) {
    return this.collections.find(item => item.name === name) ?? null
  }

  async ingest(collectionId, chat) {
    if (this.failNextIngest) {
      this.failNextIngest = false
      throw new ArchiveError('network', 'archive is offline')
    }
    assert.equal(collectionId, 'collection-one')
    this.ingestCalls.push(structuredClone(chat))
    let entry = this.chats.get(chat.id)
    if (!entry) {
      entry = {
        chat: structuredClone(chat), messages: new Map(), events: new Map(), attachments: new Map(),
        versions: new Map(), files: new Set(),
      }
      this.chats.set(chat.id, entry)
    } else {
      if (chat.refreshTitle && chat.title) entry.chat.title = chat.title
      if (chat.refreshModel && chat.model) entry.chat.model = chat.model
    }
    for (const message of chat.messages) {
      if (!entry.messages.has(message.id)) entry.messages.set(message.id, structuredClone(message))
      if (!entry.versions.has(message.id)) entry.versions.set(message.id, new Set())
      entry.versions.get(message.id).add(messageVersionHash(message.text, message.raw))
      this.messageChats.set(`archive-${message.id}`, entry)
    }
    for (const event of chat.events ?? []) {
      if (!entry.events.has(event.id) || JSON.stringify(entry.events.get(event.id)) !== JSON.stringify(event)) {
        entry.events.set(event.id, structuredClone(event))
      }
    }
    const missingAttachments = {}
    for (const message of chat.messages) {
      const archiveMessageId = `archive-${message.id}`
      const missing = (message.attachments ?? []).map(attachment => attachment.id)
        .filter(attachmentId => !this.uploaded.has(`${archiveMessageId}\u0000${attachmentId}`))
      if (missing.length > 0) missingAttachments[message.id] = missing
    }
    return {
      id: `archive-${chat.id}`,
      messages: Object.fromEntries([...new Set(chat.messages.map(message => message.id))]
        .map(id => [id, `archive-${id}`])),
      missingAttachments,
    }
  }

  async uploadBytes(messageId, external, name, mime, bytes) {
    if (this.failNextUpload) {
      this.failNextUpload = false
      throw new ArchiveError('network', 'upload failed')
    }
    this.uploaded.add(`${messageId}\u0000${external}`)
    const entry = this.messageChats.get(messageId)
    if (entry && messageId.startsWith('archive-')) {
      entry.files.add(`${messageId.slice('archive-'.length)}\u0000${external}`)
    }
    this.uploads.push({ messageId, external, name, mime, bytes: Buffer.from(bytes), streamed: false })
    return { id: `file-${external}` }
  }

  async uploadStream(messageId, external, name, mime, source) {
    if (this.failNextUpload) {
      this.failNextUpload = false
      throw new ArchiveError('network', 'upload failed')
    }
    const chunks = []
    for await (const chunk of source) chunks.push(Buffer.from(chunk))
    this.uploaded.add(`${messageId}\u0000${external}`)
    const entry = this.messageChats.get(messageId)
    if (entry && messageId.startsWith('archive-')) {
      entry.files.add(`${messageId.slice('archive-'.length)}\u0000${external}`)
    }
    this.uploads.push({ messageId, external, name, mime, bytes: Buffer.concat(chunks), streamed: true })
    return { id: `file-${external}` }
  }
}

class CheckpointArchive extends FakeArchive {
  constructor() {
    super()
    this.checkCalls = 0
    this.manifestCalls = []
  }

  async syncCheck(collectionId, body) {
    this.checkCalls += 1
    assert.equal(collectionId, 'collection-one')
    const entry = this.chats.get(body.id)
    if (!entry) return { chatExists: false, matches: false }
    if (body.refreshTitle && body.title) entry.chat.title = body.title
    if (body.refreshModel && body.model) entry.chat.model = body.model
    const messages = [...entry.versions.entries()].map(([id, hashes]) => ({ id, hashes: [...hashes] }))
    const events = [...entry.events.entries()].map(([id, event]) => ({
      id, hash: eventVersionHash(event.kind, event.payload, event.time),
    }))
    const attachments = [...entry.files].map(key => {
      const [message, id] = key.split('\u0000')
      return { message, id }
    })
    return {
      chatExists: true,
      matches: checkpointDigest({ messages, events, attachments }) === body.checkpoint,
    }
  }

  async syncManifest(collectionId, body) {
    this.manifestCalls.push(structuredClone(body))
    assert.equal(collectionId, 'collection-one')
    const entry = this.chats.get(body.id)
    if (!entry) return { chatExists: false }
    const messages = {}
    const missingMessages = []
    const missingHashes = {}
    for (const message of body.messages ?? []) {
      if (!entry.messages.has(message.id)) {
        missingMessages.push(message.id)
        continue
      }
      messages[message.id] = `archive-${message.id}`
      const have = entry.versions.get(message.id) ?? new Set()
      const missing = (message.hashes ?? []).filter(hash => !have.has(hash))
      if (missing.length > 0) missingHashes[message.id] = missing
    }
    const eventHashes = new Map()
    for (const event of body.eventVersions ?? []) {
      eventHashes.set(event.id, new Set(event.hashes ?? [event.hash]))
    }
    const requestedEvents = new Set([...(body.events ?? []), ...eventHashes.keys()])
    const missingEvents = [...requestedEvents].filter(id => {
      const stored = entry.events.get(id)
      if (!stored) return true
      const hashes = eventHashes.get(id)
      if (!hashes) return false
      return !hashes.has(eventVersionHash(stored.kind, stored.payload, stored.time))
    })
    const missingAttachments = {}
    for (const attachment of body.attachments ?? []) {
      if (entry.files.has(`${attachment.message}\u0000${attachment.id}`)) continue
      if (!missingAttachments[attachment.message]) missingAttachments[attachment.message] = []
      if (!missingAttachments[attachment.message].includes(attachment.id)) {
        missingAttachments[attachment.message].push(attachment.id)
      }
    }
    return { chatExists: true, messages, missingMessages, missingHashes, missingEvents, missingAttachments }
  }
}

class SessionFailingArchive extends FakeArchive {
  constructor() {
    super()
    this.failures = new Map()
  }

  async ingest(collectionId, chat) {
    const failure = this.failures.get(chat.id)
    if (failure) throw failure
    return await super.ingest(collectionId, chat)
  }
}

class SlowArchive extends FakeArchive {
  constructor() {
    super()
    this.blocked = null
    this.started = null
  }

  async ingest(collectionId, chat) {
    if (!this.blocked) {
      let release
      this.blocked = new Promise(resolve => { release = resolve })
      this.release = release
      this.started?.()
    }
    await this.blocked
    return await super.ingest(collectionId, chat)
  }
}

class LegacyCheckpointArchive extends FakeArchive {
  async syncCheck() { throw new ArchiveError('not_found', 'checkpoint endpoint is missing') }
  async syncManifest() { throw new ArchiveError('not_found', 'manifest endpoint is missing') }
}

function sourceOf(sessions) {
  const map = new Map(sessions.map(item => [item.id, item]))
  return {
    async listSessions() {
      return sessions.map(item => ({ id: item.id, header: item.header }))
    },
    async readSession(id) {
      const item = map.get(id)
      if (!item) throw new Error('session missing')
      return { header: item.header, events: item.events }
    },
    async readTitle(id) {
      const item = map.get(id)
      return item?.title ? { title: item.title } : undefined
    },
  }
}

const defaultAttachments = {
  async readImage(ref) {
    return Buffer.from(`image-bytes:${ref.attachmentId}`)
  },
  readFileStream(ref) {
    return (async function* () {
      yield Buffer.from('file-bytes:')
      yield Buffer.from(ref.attachmentId)
    })()
  },
}

async function fixture(sessions, options = {}) {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-dsh-'))
  const state = new StateStore(path.join(root, 'state.json'))
  const archive = options.archive ?? new FakeArchive()
  const source = sourceOf(sessions)
  const engine = new SyncEngine({
    config: {
      account: 'test-account', collection: 'DeepSeek Harness',
      includeSubagents: options.includeSubagents !== false,
      targetKey: options.targetKey ?? 'target-one',
      options: {
        flushDebounceMs: 1, retryBaseMs: options.retryBaseMs ?? 1, retryMaxMs: options.retryMaxMs ?? 5,
        ...(options.reconcileIntervalMs === undefined ? {} : { reconcileIntervalMs: options.reconcileIntervalMs }),
      },
    },
    state, client: archive, source, attachments: options.attachments ?? defaultAttachments,
    logger: { warn() {} },
  })
  await engine.initialize()
  return { root, state, archive, source, engine, cleanup: () => rm(root, { recursive: true, force: true }) }
}

async function waitUntil(predicate, timeoutMs = 1000) {
  const started = Date.now()
  while (Date.now() - started < timeoutMs) {
    if (await predicate()) return true
    await new Promise(resolve => setTimeout(resolve, 5))
  }
  return false
}

function memoryTokenStore({ read = null, write = null, present = Boolean(read || write), revoked = {} } = {}) {
  const state = { read, write }
  let exists = present
  const revokedState = { read: revoked.read === true, write: revoked.write === true }
  return {
    supported: true,
    state,
    get present() { return exists },
    async load() { return { ...state } },
    get(which) { return state[which] ?? null },
    isRevoked(which) { return revokedState[which] === true },
    async replace(tokens, markers = {}) {
      state.read = typeof tokens?.read === 'string' && tokens.read.length > 0 ? tokens.read : null
      state.write = typeof tokens?.write === 'string' && tokens.write.length > 0 ? tokens.write : null
      revokedState.read = markers?.read === true
      revokedState.write = markers?.write === true
      exists = true
    },
    async set(which, token) { state[which] = token; revokedState[which] = false; exists = true },
    async unset(which) { state[which] = null; revokedState[which] = true; exists = true },
    async remove() { state.read = null; state.write = null; revokedState.read = false; revokedState.write = false; exists = false },
    info() {
      return {
        read: { configured: Boolean(state.read), revoked: revokedState.read, writable: true },
        write: { configured: Boolean(state.write), revoked: revokedState.write, writable: true },
      }
    },
  }
}

function managerConfig(overrides = {}) {
  const ref = value => ({ get: () => value })
  return {
    archiveUrl: ref(overrides.archiveUrl ?? 'http://127.0.0.1:52800'),
    archiveExecutable: ref(overrides.archiveExecutable ?? 'C:\\missing\\Alexish.Archive.exe'),
    account: ref('test-account'),
    syncEnabled: ref(overrides.syncEnabled ?? false),
    includeSubagents: ref(overrides.includeSubagents ?? true),
    reconcileMinutes: ref(overrides.reconcileMinutes ?? 60),
  }
}

test('mapper keeps text, reasoning, attachments and technical events', () => {
  const user = mapEvent(USER)
  assert.equal(user.kind, 'message')
  assert.equal(user.message.role, 'user')
  assert.equal(user.message.text, 'Find the horizon marker')
  assert.equal(user.message.attachments.length, 1)
  assert.equal(user.message.attachments[0].id, 'image-one')
  assert.equal(user.message.attachments[0].mime, 'image/png')
  assert.equal(user.uploads[0].messageId, 'dsh-message:msg-user')

  const assistant = mapEvent(ASSISTANT)
  assert.equal(assistant.message.text, 'Check the archive\nThe answer is in the archive.')
  assert.equal(inferModel([USER, ASSISTANT]), 'deepseek-chat')

  const tool = mapEvent(TOOL_CALL)
  assert.equal(tool.kind, 'event')
  assert.equal(tool.event.kind, 'dsh:tool/call')
  assert.equal(tool.event.id, 'dsh-event:2')

  const emptySurface = mapEvent({ type: 'developer/message', seq: 9, data: { message: { id: 'empty', content: [{ type: 'tool-addition', toolName: 'x' }] } } })
  assert.equal(emptySurface.kind, 'event')
  assert.equal(sessionCreatedAt(HEADER), new Date(1700000000000).toISOString())
  assert.equal(chatTitle([USER], undefined, 'session-one'), 'Find the horizon marker')
  assert.equal(authoritativeTitle([USER], undefined), 'Find the horizon marker')
  assert.equal(authoritativeTitle([TOOL_CALL], undefined), null)
  assert.equal(chatTitle([], { title: '  Named   session ' }, 'session-one'), 'Named session')
  assert.equal(chatTitle([], undefined, 'abcdefghijk'), 'DeepSeek Harness abcdefgh')
})

test('state persists and resets for another archive target', async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-dsh-state-'))
  try {
    const file = path.join(root, 'state.json')
    const first = new StateStore(file)
    await first.load()
    assert.equal(await first.ensureTarget('target-a'), true)
    await first.setSession('session-one', 7)
    const second = new StateStore(file)
    await second.load()
    assert.equal(second.getSession('session-one').lastSeq, 7)
    assert.equal(await second.ensureTarget('target-b'), true)
    assert.equal(second.getSession('session-one'), undefined)
    await writeFile(file, '{broken', 'utf8')
    await assert.rejects(new StateStore(file).load(), error => error?.code === 'state_invalid')
  } finally {
    await rm(root, { recursive: true, force: true })
  }
})

test('archive URL is loopback-only and chunk uploads are deterministic', async () => {
  assert.equal(normalizeArchiveUrl('http://127.0.0.1:52800/'), 'http://127.0.0.1:52800')
  assert.throws(() => normalizeArchiveUrl('http://localhost:52800'), /127\.0\.0\.1/)
  assert.throws(() => normalizeArchiveUrl('http://127.0.0.1:52800/api'), /127\.0\.0\.1/)
  assert.equal(deterministicUploadId('same'), deterministicUploadId('same'))
  assert.notEqual(deterministicUploadId('same'), deterministicUploadId('other'))

  const calls = []
  const body = Buffer.alloc(2 * 1024 * 1024 + 7, 1)
  const fetcher = async (url, init) => {
    calls.push({ url, method: init.method, length: Buffer.isBuffer(init.body) ? init.body.length : null })
    if (url.endsWith('/complete?external=img&name=a.bin&mime=application%2Foctet-stream&size=2097159')) {
      return new Response('{"id":"file-one"}', { status: 200 })
    }
    return new Response('{"offset":true}', { status: 200 })
  }
  const client = new ArchiveClient({ url: 'http://127.0.0.1:52800', token: 'write-token', fetchImpl: fetcher })
  await client.uploadStream('message-one', 'img', 'a.bin', 'application/octet-stream',
    (async function* () { yield body })())
  assert.equal(calls.length, 4)
  assert.deepEqual(calls.slice(0, 3).map(call => call.length), [1048576, 1048576, 7])
  assert.match(calls[0].url, /offset=0/)
  assert.match(calls[1].url, /offset=1048576/)
  assert.match(calls[2].url, /offset=2097152/)
  assert.match(calls[3].url, /\/complete\?/)
})

test('full reconciliation replays history idempotently and a restart sees the new event', async () => {
  const sessions = [session()]
  const env = await fixture(sessions)
  try {
    await env.engine.scanAll()
    const chat = env.archive.chats.get('session-one')
    assert.ok(chat)
    assert.equal(chat.chat.title, 'Archive test session')
    assert.equal(chat.chat.model, 'deepseek-chat')
    assert.equal(chat.chat.createdAt, new Date(1700000000000).toISOString())
    assert.equal(chat.messages.size, 2)
    assert.equal(chat.events.size, 2)
    assert.equal(env.archive.uploads.length, 1)
    assert.equal(env.archive.uploads[0].bytes.toString(), 'image-bytes:image-one')
    assert.equal(env.state.getSession('session-one').lastSeq, 2)

    await env.engine.scanAll()
    assert.equal(env.archive.ingestCalls.length, 2)
    assert.equal(env.archive.chats.get('session-one').messages.size, 2)
    assert.equal(env.archive.uploads.length, 1)

    const next = { ...USER, seq: 3, time: 1700000003000, data: { id: 'msg-next', role: 'user', source: { kind: 'user' }, content: [{ type: 'text', text: 'Next marker' }] } }
    sessions[0].events.push(next)
    const restarted = new SyncEngine({
      config: { account: 'test-account', collection: 'DeepSeek Harness', includeSubagents: true, targetKey: 'target-one' },
      state: new StateStore(path.join(env.root, 'state.json')), client: env.archive,
      source: sourceOf(sessions), attachments: defaultAttachments, logger: { warn() {} },
    })
    await restarted.scanAll()
    assert.equal(env.archive.chats.get('session-one').messages.size, 3)
    assert.equal(restarted.state.getSession('session-one').lastSeq, 3)
  } finally {
    await env.cleanup()
  }
})

test('outage and attachment failure do not advance the cursor; retry stays idempotent', async () => {
  const sessions = [session()]
  const env = await fixture(sessions)
  try {
    env.archive.failNextIngest = true
    await assert.rejects(() => env.engine.scanAll(), error => error?.code === 'network')
    assert.equal(env.archive.chats.size, 0)
    assert.equal(env.state.getSession('session-one'), undefined)

    env.archive.failNextUpload = true
    await assert.rejects(() => env.engine.scanAll(), error => error?.code === 'network')
    assert.equal(env.state.getSession('session-one'), undefined)
    assert.equal(env.archive.uploads.length, 0)

    await env.engine.scanAll()
    const chat = env.archive.chats.get('session-one')
    assert.equal(chat.messages.size, 2)
    assert.equal(chat.events.size, 2)
    assert.equal(env.archive.uploads.length, 1)
    assert.equal(env.state.getSession('session-one').lastSeq, 2)
  } finally {
    await env.cleanup()
  }
})

test('live events are flushed by sequence and a gap falls back to the log', async () => {
  const sessions = [session()]
  const env = await fixture(sessions)
  try {
    await env.engine.scanAll()
    const next = { ...USER, seq: 3, time: 1700000003000, data: { id: 'msg-three', role: 'user', source: { kind: 'user' }, content: [{ type: 'text', text: 'Live marker' }] } }
    sessions[0].events.push(next)
    env.engine.notifyEvent('session-one', next)
    await env.engine.flushLive('session-one')
    assert.equal(env.archive.chats.get('session-one').messages.size, 3)
    assert.equal(env.state.getSession('session-one').lastSeq, 3)

    const fifth = { ...next, seq: 5, data: { id: 'msg-five', role: 'user', source: { kind: 'user' }, content: [{ type: 'text', text: 'Fifth' }] } }
    const fourth = { ...next, seq: 4, data: { id: 'msg-four', role: 'user', source: { kind: 'user' }, content: [{ type: 'text', text: 'Fourth' }] } }
    sessions[0].events.push(fourth, fifth)
    env.engine.notifyEvent('session-one', fifth)
    await env.engine.flushLive('session-one')
    assert.equal(env.archive.chats.get('session-one').messages.size, 3)
    assert.equal(env.engine.isWaiting('session-one'), true)
    env.engine.notifyEvent('session-one', fourth)
    assert.equal(await waitUntil(() => !env.engine.isWaiting('session-one')), true)
    await env.engine.processTargeted(new AbortController().signal)
    assert.equal(env.archive.chats.get('session-one').messages.size, 5)
    assert.equal(env.state.getSession('session-one').lastSeq, 5)
  } finally {
    await env.cleanup()
  }
})

test('subagent sessions follow the configured import policy', async () => {
  const main = session()
  const child = session([], { ...HEADER, id: 'session-child', origin: 'subagent', parentSession: 'session-one' })
  const env = await fixture([main, child], { includeSubagents: false })
  try {
    await env.engine.scanAll()
    assert.equal(env.archive.chats.has('session-one'), true)
    assert.equal(env.archive.chats.has('session-child'), false)
    const childEvent = { ...USER, seq: 0, data: { ...USER.data, id: 'child-user' } }
    child.events.push(childEvent)
    env.engine.notifyEvent('session-child', childEvent)
    assert.equal(env.engine.live.has('session-child'), false)
    env.engine.notifyEvent('session-child', childEvent, { origin: 'subagent' })
    assert.equal(env.engine.live.has('session-child'), false)
    assert.equal(env.archive.chats.has('session-child'), false)
  } finally {
    await env.cleanup()
  }
})

test('invalid sync state is reset and history is checked again', async () => {
  const sessions = [session()]
  const env = await fixture(sessions)
  try {
    await writeFile(path.join(env.root, 'state.json'), '{broken', 'utf8')
    const recovered = new SyncEngine({
      config: { account: 'test-account', collection: 'DeepSeek Harness', includeSubagents: true, targetKey: 'target-one' },
      state: new StateStore(path.join(env.root, 'state.json')), client: env.archive,
      source: sourceOf(sessions), attachments: defaultAttachments, logger: { warn() {} },
    })
    await recovered.initialize()
    await recovered.scanAll()
    assert.equal(env.archive.chats.get('session-one').messages.size, 2)
    assert.equal(recovered.state.getSession('session-one').lastSeq, 2)
  } finally {
    await env.cleanup()
  }
})

test('the Host manager registers the existing MCP bridge with the read token', async () => {
  const ref = value => ({ get: () => value })
  const calls = []
  let disposed = false
  const mcpManager = {
    register(name, entry) {
      calls.push({ name, entry })
      return () => { disposed = true }
    },
    list() { return [] },
  }
  const ctx = {
    logger: { warn() {} },
    credentials: {
      async resolve() { return undefined },
      async describe() { return { configured: false, writable: false } },
    },
    get(name) {
      if (name === 'mcpManager') return mcpManager
      return undefined
    },
  }
  const manager = new Manager(ctx, {
    archiveUrl: ref('http://127.0.0.1:52800'),
    archiveExecutable: ref(process.execPath),
    account: ref('test-account'),
    syncEnabled: ref(false),
    includeSubagents: ref(true),
  }, { tokenStore: memoryTokenStore({ read: 'read-token' }) })
  await manager.start()
  assert.equal(calls.length, 1)
  assert.equal(calls[0].name, 'alexish-archive')
  assert.equal(calls[0].entry.transport, 'stdio')
  assert.equal(calls[0].entry.command, process.execPath)
  assert.deepEqual(calls[0].entry.args, ['--mcp'])
  assert.equal(calls[0].entry.env.ALEXISH_ARCHIVE_URL, 'http://127.0.0.1:52800')
  assert.equal(calls[0].entry.env.ALEXISH_ARCHIVE_TOKEN, 'read-token')
  assert.equal(calls[0].entry.expandTemplates, false)
  await manager.stop()
  assert.equal(disposed, true)
})

test('the Host manager exposes configuration and status without secrets', async () => {
  const ref = value => ({ get: () => value })
  const ctx = {
    logger: { warn() {} },
    credentials: {
      async resolve() { return undefined },
      async describe() { return { configured: true, writable: true } },
    },
    get(name) {
      if (name === 'mcpManager') return { register() { throw new Error('unexpected') }, list() { return [] } }
      return undefined
    },
  }
  const manager = new Manager(ctx, {
    archiveUrl: ref(''),
    archiveExecutable: ref(''),
    account: ref('desktop'),
    syncEnabled: ref(false),
    includeSubagents: ref(true),
    reconcileMinutes: ref(45),
  }, { tokenStore: memoryTokenStore({ read: 'read-secret', write: 'write-secret' }) })
  await manager.start()
  const status = await manager.status()
  assert.equal(status.ok, true)
  assert.equal(status.config.account, 'desktop')
  assert.equal(status.config.collection, 'DeepSeek Harness')
  assert.equal(status.config.reconcileMinutes, 45)
  assert.equal(status.credentials.read.configured, true)
  assert.equal(status.credentials.write.configured, true)
  assert.equal(status.sync.state, 'disabled')
  assert.equal(status.mcp.available, true)
  assert.equal(status.mcp.registered, false)
  assert.ok(!JSON.stringify(status).includes('read-secret'))
  assert.ok(!JSON.stringify(status).includes('write-secret'))
  await manager.stop()
})

test('full reconciliation restores history lost after an archive rollback at the same target', async () => {
  const sessions = [session()]
  const env = await fixture(sessions)
  try {
    await env.engine.scanAll()
    const older = structuredClone(env.archive.chats.get('session-one'))
    const next = { ...USER, seq: 3, time: 1700000003000, data: { id: 'msg-next', role: 'user', source: { kind: 'user' }, content: [{ type: 'text', text: 'After backup' }] } }
    sessions[0].events.push(next)
    await env.engine.scanAll()
    assert.equal(env.archive.chats.get('session-one').messages.size, 3)
    env.archive.chats.set('session-one', older)
    assert.equal(env.archive.chats.get('session-one').messages.size, 2)
    await env.engine.scanAll()
    assert.equal(env.archive.chats.get('session-one').messages.size, 3)
    assert.equal(env.state.getSession('session-one').lastSeq, 3)
  } finally {
    await env.cleanup()
  }
})

test('one unavailable attachment does not block other sessions and retries independently', async () => {
  const badUser = structuredClone(USER)
  badUser.data.id = 'bad-user'
  badUser.data.content = [
    { type: 'text', text: 'Bad attachment' },
    { type: 'image', attachment: { attachmentId: 'bad-image', mediaType: 'image/png', bytes: 1, width: 1, height: 1, name: 'bad.png' } },
  ]
  const bad = session([badUser, ASSISTANT, TOOL_CALL], { ...HEADER, id: 'session-bad' })
  const good = session([USER, ASSISTANT, TOOL_CALL], { ...HEADER, id: 'session-good' })
  let badAvailable = false
  const attachments = {
    async readImage(ref) {
      if (ref.attachmentId === 'bad-image' && !badAvailable) throw new Error('temporarily missing')
      return Buffer.from(`image:${ref.attachmentId}`)
    },
    readFileStream(ref) {
      return (async function* () { yield Buffer.from(`file:${ref.attachmentId}`) })()
    },
  }
  const env = await fixture([bad, good], {
    attachments, retryBaseMs: 20, retryMaxMs: 40, reconcileIntervalMs: 60_000,
  })
  try {
    await env.engine.start()
    assert.equal(await waitUntil(() => env.archive.chats.has('session-good')), true)
    assert.equal(env.archive.chats.get('session-good').messages.size, 2)
    assert.equal(env.archive.chats.has('session-bad'), true)
    assert.equal(env.archive.uploads.some(item => item.external === 'bad-image'), false)
    assert.equal(env.engine.sessionErrors().some(item => item.sessionId === 'session-bad'), true)
    badAvailable = true
    assert.equal(await waitUntil(() => env.archive.uploads.some(item => item.external === 'bad-image')), true)
    assert.equal(await waitUntil(() => env.engine.sessionErrors().length === 0), true)
    assert.equal(env.archive.chats.get('session-bad').messages.size, 2)
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('an empty log with a pending live event backs off instead of spinning', async () => {
  const empty = session([], { ...HEADER, id: 'session-empty' })
  const env = await fixture([empty], {
    retryBaseMs: 20, retryMaxMs: 40, reconcileIntervalMs: 60_000,
  })
  try {
    let reads = 0
    const original = env.source.readSession.bind(env.source)
    env.source.readSession = async id => {
      reads += 1
      return await original(id)
    }
    env.engine.notifyEvent('session-empty', { ...TOOL_CALL, seq: 5, data: { ...TOOL_CALL.data, callId: 'live-call' } })
    await env.engine.start()
    await new Promise(resolve => setTimeout(resolve, 150))
    assert.ok(reads < 15, `expected backoff, readSession was called ${reads} times`)
    assert.equal(env.engine.getStatus().pendingSessions > 0, true)
    assert.equal(env.engine.live.has('session-empty'), true)
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('title and model refresh when the session evolves after the first event', async () => {
  const header = { ...HEADER, id: 'session-title' }
  const item = { id: 'session-title', header, events: [{ ...TOOL_CALL, seq: 0 }] }
  const env = await fixture([item])
  try {
    await env.engine.scanAll()
    assert.equal(env.archive.chats.get('session-title').chat.title, 'DeepSeek Harness session-')
    assert.equal(env.archive.chats.get('session-title').chat.model, null)
    item.title = 'Named later'
    item.events.push(
      { ...USER, seq: 1, data: { ...USER.data, id: 'title-user' } },
      { ...ASSISTANT, seq: 2, data: { ...ASSISTANT.data, message: { ...ASSISTANT.data.message, id: 'title-assistant' } } },
      { type: 'session/title', seq: 3, time: 1700000003000, data: { title: 'Named later', messageSeqs: [1], source: { kind: 'fallback' } } },
    )
    env.engine.notifyEvent('session-title', item.events.at(-1), { origin: 'user' })
    await env.engine.processMetadata(new AbortController().signal)
    assert.equal(env.archive.chats.get('session-title').chat.title, 'Named later')
    assert.equal(env.archive.chats.get('session-title').chat.model, 'deepseek-chat')
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('matching checkpoint restores stale archive title and model regardless of local cache', async () => {
  const archive = new CheckpointArchive()
  const item = session()
  item.title = 'Current source title'
  const env = await fixture([item], { archive })
  try {
    await env.engine.scanAll()
    const entry = archive.chats.get('session-one')
    assert.equal(entry.chat.title, 'Current source title')
    assert.equal(entry.chat.model, 'deepseek-chat')
    // Model an archive restored from an older backup: history is identical,
    // so the checkpoint matches, but metadata is stale. The engine's local
    // metadata cache still holds the current values and must not suppress the
    // refresh.
    entry.chat.title = 'Old restored title'
    entry.chat.model = 'old-restored-model'
    const ingests = archive.ingestCalls.length
    await env.engine.scanAll()
    assert.equal(archive.chats.get('session-one').chat.title, 'Current source title')
    assert.equal(archive.chats.get('session-one').chat.model, 'deepseek-chat')
    assert.equal(archive.ingestCalls.length, ingests, 'matching history is still not resent')
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('archive rollback with missing history refreshes title and model without relying on cache', async () => {
  const archive = new CheckpointArchive()
  const item = session()
  item.title = 'First title'
  const env = await fixture([item], { archive })
  try {
    await env.engine.scanAll()
    const older = structuredClone(archive.chats.get('session-one'))
    item.title = 'Second title'
    item.events.push(
      { ...USER, seq: 3, time: 1700000003000, data: { ...USER.data, id: 'later-user', content: [{ type: 'text', text: 'Later' }] } },
      {
        ...ASSISTANT,
        seq: 4,
        time: 1700000004000,
        data: {
          ...ASSISTANT.data,
          message: {
            ...ASSISTANT.data.message,
            id: 'later-assistant',
            source: { ...ASSISTANT.data.message.source, model: 'deepseek-new-model' },
          },
        },
      },
    )
    await env.engine.scanAll()
    assert.equal(archive.chats.get('session-one').chat.title, 'Second title')
    assert.equal(archive.chats.get('session-one').chat.model, 'deepseek-new-model')
    // Restore the old snapshot after the local metadata cache learned the new
    // values. The next full reconciliation must repair history and metadata.
    archive.chats.set('session-one', older)
    await env.engine.scanAll()
    const restored = archive.chats.get('session-one')
    assert.equal(restored.messages.size, 4)
    assert.equal(restored.chat.title, 'Second title')
    assert.equal(restored.chat.model, 'deepseek-new-model')
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('metadata-only refresh reaches the archive even when the local cache already matches', async () => {
  const sessions = [session()]
  const env = await fixture(sessions)
  try {
    await env.engine.scanAll()
    const entry = env.archive.chats.get('session-one')
    entry.chat.title = 'Old title'
    entry.chat.model = 'old-model'
    env.engine.metadataRefresh.add('session-one')
    await env.engine.processMetadata(new AbortController().signal)
    assert.equal(env.archive.chats.get('session-one').chat.title, 'Archive test session')
    assert.equal(env.archive.chats.get('session-one').chat.model, 'deepseek-chat')
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('a listSessions error automatically retries full reconciliation with backoff', async () => {
  const sessions = [session()]
  const env = await fixture(sessions, { retryBaseMs: 30, retryMaxMs: 60, reconcileIntervalMs: 60_000 })
  const listCalls = []
  const original = env.source.listSessions.bind(env.source)
  env.source.listSessions = async () => {
    listCalls.push(Date.now())
    if (listCalls.length <= 2) throw new Error('session listing is temporarily unavailable')
    return await original()
  }
  try {
    await env.engine.start()
    assert.equal(await waitUntil(() => env.archive.chats.has('session-one'), 3000), true)
    assert.equal(listCalls.length >= 3, true)
    assert.equal(listCalls[1] - listCalls[0] >= 15, true, 'first retry waits for the configured backoff')
    assert.equal(listCalls[2] - listCalls[1] >= 25, true, 'subsequent retry uses increasing backoff')
    assert.equal(await waitUntil(() => env.engine.getStatus().state === 'idle', 1000), true)
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('periodic full reconciliation restores an archive chat lost at the same address', async () => {
  const sessions = [session()]
  const env = await fixture(sessions, { reconcileIntervalMs: 80 })
  try {
    await env.engine.start()
    assert.equal(await waitUntil(() => env.archive.chats.has('session-one')), true)
    assert.equal(await waitUntil(() => env.engine.getStatus().state === 'idle'), true)
    env.archive.chats.delete('session-one')
    assert.equal(env.archive.chats.has('session-one'), false)
    assert.equal(await waitUntil(() => env.archive.chats.has('session-one')), true)
    assert.equal(env.archive.chats.get('session-one').messages.size, 2)
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('connection diagnostics require usable write, read and executable paths', async () => {
  const ctx = {
    logger: { warn() {} },
    credentials: {
      async resolve() { return undefined },
      async unset() { return true },
    },
    get() { return undefined },
  }
  const clientFactory = ({ token }) => ({
    async listCollections() {
      if (token === 'write-token' || token === 'read-token') return [{ name: 'DeepSeek Harness' }]
      if (token === 'write-no-collection') return []
      throw new ArchiveError('unauthorized', 'bad token')
    },
  })
  const manager = new Manager(ctx, managerConfig(), {
    tokenStore: memoryTokenStore({ read: null, write: 'write-token' }),
    clientFactory,
    existsFile: async () => false,
  })
  try {
    await manager.loadTokens()
    const partial = await manager.testConnection()
    assert.equal(partial.ok, false)
    assert.equal(partial.write.ok, true)
    assert.equal(partial.write.collectionFound, true)
    assert.equal(partial.read.configured, false)
    assert.equal(partial.executable.ok, false)
    assert.deepEqual(partial.problems, ['missing_executable', 'missing_read_token'])

    manager.tokens = { read: 'read-token', write: 'write-token' }
    manager.existsFile = async () => true
    const healthy = await manager.testConnection()
    assert.equal(healthy.ok, true)
    assert.deepEqual(healthy.problems, [])

    manager.tokens = { read: 'bad-read', write: 'write-token' }
    const badRead = await manager.testConnection()
    assert.equal(badRead.ok, false)
    assert.equal(badRead.problems.includes('read_failed'), true)

    manager.tokens = { read: 'read-token', write: 'write-no-collection' }
    const noCollection = await manager.testConnection()
    assert.equal(noCollection.ok, false)
    assert.equal(noCollection.problems.includes('collection_missing'), true)
  } finally {
    await manager.stop()
  }
})

test('archive detection reads the lowercase launch state written on Windows', async () => {
  const local = await mkdtemp(path.join(os.tmpdir(), 'alexish-launch-'))
  try {
    await mkdir(path.join(local, 'Alexish AI'), { recursive: true })
    const anchorRoot = path.join(local, 'anchor data')
    const aliasRoot = path.join(local, 'alias data')
    await mkdir(anchorRoot, { recursive: true })
    await mkdir(aliasRoot, { recursive: true })
    await writeFile(path.join(local, 'Alexish AI', 'Archive-launch.json'), JSON.stringify({
      anchor: anchorRoot,
      aliases: [aliasRoot],
    }))
    await writeFile(path.join(anchorRoot, 'instance.json'), JSON.stringify({ url: 'http://127.0.0.1:1111' }))
    await writeFile(path.join(aliasRoot, 'instance.json'), JSON.stringify({ url: 'http://127.0.0.1:2222' }))
    const manager = new Manager({ logger: { warn() {} } }, managerConfig({ archiveUrl: '' }), {
      tokenStore: memoryTokenStore(),
      localAppData: local,
      healthCheck: async url => url.endsWith(':2222'),
      existsFile: async () => false,
    })
    const found = await manager.detectArchive()
    assert.equal(found.url, 'http://127.0.0.1:2222')
    assert.equal(found.executable, null)
  } finally {
    await rm(local, { recursive: true, force: true })
  }
})

test('DPAPI token storage keeps token values out of the file', { skip: process.platform !== 'win32', timeout: 30_000 }, async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-tokens-'))
  try {
    const file = path.join(root, 'tokens.json')
    const store = new TokenStore(file)
    await store.load()
    await store.set('read', 'dsh-read-secret')
    await store.set('write', 'dsh-write-secret')
    const raw = await readFile(file, 'utf8')
    assert.equal(raw.includes('dsh-read-secret'), false)
    assert.equal(raw.includes('dsh-write-secret'), false)
    assert.equal(JSON.parse(raw).protection, 'dpapi-current-user')
    const second = new TokenStore(file)
    await second.load()
    assert.equal(second.get('read'), 'dsh-read-secret')
    assert.equal(second.get('write'), 'dsh-write-secret')
    const third = new TokenStore(file)
    await third.load()
    await Promise.all([
      third.set('read', 'concurrent-read'),
      third.set('write', 'concurrent-write'),
    ])
    const fourth = new TokenStore(file)
    await fourth.load()
    assert.equal(fourth.get('read'), 'concurrent-read')
    assert.equal(fourth.get('write'), 'concurrent-write')
    await fourth.unset('read')
    const fifth = new TokenStore(file)
    await fifth.load()
    assert.equal(fifth.get('read'), null)
    assert.equal(fifth.isRevoked('read'), true)
    await writeFile(file, '{broken', 'utf8')
    await assert.rejects(() => new TokenStore(file).load(), error => error?.code === 'token_store_invalid')
  } finally {
    await rm(root, { recursive: true, force: true })
  }
})

test('legacy plaintext DSH credentials are migrated and removed without writing new secrets there', async () => {
  const legacy = {
    ALEXISH_ARCHIVE_DSH_READ_TOKEN: 'legacy-read',
    ALEXISH_ARCHIVE_DSH_WRITE_TOKEN: 'legacy-write',
  }
  const unsets = []
  let sets = 0
  const ctx = {
    logger: { warn() {} },
    credentials: {
      async resolve(ref) { return legacy[ref] ? { value: legacy[ref], source: 'file' } : undefined },
      async unset(ref) { unsets.push(ref); delete legacy[ref]; return true },
      async set() { sets += 1 },
    },
    get() { return undefined },
  }
  const tokens = memoryTokenStore()
  const manager = new Manager(ctx, managerConfig(), { tokenStore: tokens })
  try {
    await manager.loadTokens()
    assert.deepEqual(manager.tokens, { read: 'legacy-read', write: 'legacy-write' })
    assert.deepEqual(tokens.state, { read: 'legacy-read', write: 'legacy-write' })
    assert.equal(Object.keys(legacy).length, 0)
    assert.equal(unsets.sort().join(','), 'ALEXISH_ARCHIVE_DSH_READ_TOKEN,ALEXISH_ARCHIVE_DSH_WRITE_TOKEN')
    assert.equal(sets, 0)
  } finally {
    await manager.stop()
  }
})

test('the Host manager forwards the session origin to the engine', async () => {
  const manager = new Manager({ logger: { warn() {} } }, managerConfig(), {
    tokenStore: memoryTokenStore(),
  })
  const calls = []
  manager.engine = {
    notifyEvent(id, event, context) { calls.push({ id, event, context }) },
    async stop() {},
  }
  const event = { type: 'user/message', seq: 1 }
  manager.onSessionEvent({ id: 'session-child', header: { id: 'session-child', origin: 'subagent' } }, event)
  assert.equal(calls.length, 1)
  assert.equal(calls[0].id, 'session-child')
  assert.equal(calls[0].context.origin, 'subagent')
  await manager.stop()
})

test('rotating the read token re-registers MCP with the new value', async () => {
  const calls = []
  let disposed = 0
  const mcpManager = {
    register(name, entry) {
      calls.push({ name, entry })
      return () => { disposed += 1 }
    },
    list() { return [] },
  }
  const ctx = {
    logger: { warn() {} },
    credentials: {
      async resolve() { return undefined },
      async unset() { return true },
    },
    get(name) { return name === 'mcpManager' ? mcpManager : undefined },
  }
  const manager = new Manager(ctx, managerConfig({ archiveExecutable: process.execPath, syncEnabled: false }), {
    tokenStore: memoryTokenStore({ read: 'old-read' }),
  })
  try {
    await manager.start()
    assert.equal(calls.length, 1)
    assert.equal(calls[0].entry.env.ALEXISH_ARCHIVE_TOKEN, 'old-read')
    await manager.setToken('read', 'new-read')
    assert.equal(calls.length, 2)
    assert.equal(calls[1].entry.env.ALEXISH_ARCHIVE_TOKEN, 'new-read')
    assert.equal(disposed, 1)
  } finally {
    await manager.stop()
  }
})

test('state and token paths follow the active DSH profile', async () => {
  const previousHome = process.env.DSH_HOME
  const home = path.join(os.tmpdir(), 'alexish-profile-home')
  process.env.DSH_HOME = home
  const ctx = {
    logger: { warn() {} },
    credentials: { async resolve() { return undefined } },
    get(name) {
      if (name === 'profileContext') return { name: 'web-profile' }
      return undefined
    },
  }
  const manager = new Manager(ctx, managerConfig(), { tokenStore: memoryTokenStore() })
  try {
    assert.equal(manager.statePath(), path.join(home, 'state', 'alexish-archive', 'web-profile.json'))
    assert.equal(manager.tokenPath(), path.join(home, 'state', 'alexish-archive', 'tokens-web-profile.json'))
  } finally {
    if (previousHome === undefined) delete process.env.DSH_HOME
    else process.env.DSH_HOME = previousHome
    await manager.stop()
  }
})

test('checkpoint digest is canonical and order-independent', () => {
  const raw = {
    type: 'user/message', seq: 0, time: 1700000000000,
    data: { id: '1', role: 'user', content: [{ type: 'text', text: 'Привет' }], meta: { b: 2, a: [true, null, 3.5] } },
  }
  const messageOne = messageVersionHash('Привет', raw)
  const messageTwo = messageVersionHash('Second', { type: 'assistant/message', seq: 1 })
  const header = eventVersionHash('dsh:session-header', { id: 'chat-one', createdAt: 1700000000000 })
  const tool = eventVersionHash('dsh:tool/call', { seq: 2, type: 'tool/call', data: { arguments: '{}' } })
  const input = {
    messages: [
      { id: 'dsh-message:1', hashes: [messageOne] },
      { id: 'dsh-message:2', hashes: [messageTwo] },
    ],
    events: [
      { id: 'dsh-session-header', hash: header },
      { id: 'dsh-event:2', hash: tool },
    ],
    attachments: [{ message: 'dsh-message:2', id: 'att-1' }],
  }
  const reordered = {
    messages: [
      { id: 'dsh-message:2', hashes: [messageTwo] },
      { id: 'dsh-message:1', hashes: [messageOne] },
    ],
    events: [
      { id: 'dsh-event:2', hash: tool },
      { id: 'dsh-session-header', hash: header },
    ],
    attachments: [{ message: 'dsh-message:2', id: 'att-1' }],
  }
  assert.equal(messageVersionHash('Привет', {
    data: { meta: { a: [true, null, 3.5], b: 2 }, content: [{ text: 'Привет', type: 'text' }], role: 'user', id: '1' },
    time: 1700000000000, seq: 0, type: 'user/message',
  }), messageOne, 'object key order and whitespace do not affect the content hash')
  const digest = checkpointDigest(input)
  assert.equal(digest, checkpointDigest(reordered))
  assert.equal(digest, '58788f6a1ad4bace7bbd0462753382c0396d1522d9cdbfca9266d686893f9fe7')
})

test('checkpoint digest covers full original content changes under the same ids', () => {
  const text = 'Same visible text'
  const raw = {
    type: 'user/message', seq: 0,
    data: { id: 'same-id', role: 'user', content: [{ type: 'text', text }] },
  }
  const rawChanged = {
    ...raw,
    data: { ...raw.data, content: [{ type: 'text', text }], extra: 'changed beyond extracted text' },
  }
  const firstHash = messageVersionHash(text, raw)
  const secondHash = messageVersionHash(text, rawChanged)
  assert.notEqual(firstHash, secondHash)
  const event = { id: 'dsh-event:2', kind: 'dsh:tool/call', payload: { seq: 2, type: 'tool/call', arguments: '{"a":1}' } }
  const changedEvent = {
    ...event,
    payload: { seq: 2, type: 'tool/call', arguments: '{"a":2}' },
  }
  const firstEventHash = eventVersionHash(event.kind, event.payload)
  assert.notEqual(firstEventHash, eventVersionHash(changedEvent.kind, changedEvent.payload))
  const base = checkpointDigest({
    messages: [{ id: 'dsh-message:1', hashes: [firstHash] }],
    events: [{ id: event.id, hash: firstEventHash }],
  })
  assert.notEqual(checkpointDigest({
    messages: [{ id: 'dsh-message:1', hashes: [secondHash] }],
    events: [{ id: event.id, hash: firstEventHash }],
  }), base)
  assert.notEqual(checkpointDigest({
    messages: [{ id: 'dsh-message:1', hashes: [firstHash] }],
    events: [{ id: event.id, hash: eventVersionHash(changedEvent.kind, changedEvent.payload) }],
  }), base)
})

test('event version hash covers the source timestamp when it is present', () => {
  const kind = 'dsh:tool/call'
  const payload = { seq: 2, type: 'tool/call', data: { arguments: '{}' } }
  const first = eventVersionHash(kind, payload, 1700000000000)
  assert.equal(first, eventVersionHash(kind, payload, new Date(1700000000000).toISOString()))
  assert.notEqual(first, eventVersionHash(kind, payload, 1700000000001))
  assert.notEqual(first, eventVersionHash(kind, payload))
  assert.equal(eventVersionHash(kind, payload), 'bdb07bc56b3a78853d779dbeef1643c38bdba483aebec2b0e03e1f767e331e12')
  assert.equal(first, '44eb8a42072d7dc94ed7a04a3cdd60bddf1070e6574deff72eae542bd51c896e')
})

test('ArchiveClient sends checkpoint and manifest requests to collector routes', async () => {
  const requests = []
  const server = createServer(async (request, response) => {
    const chunks = []
    for await (const chunk of request) chunks.push(chunk)
    const body = JSON.parse(Buffer.concat(chunks).toString('utf8'))
    requests.push({ method: request.method, url: request.url, auth: request.headers.authorization, body })
    response.writeHead(200, { 'content-type': 'application/json' })
    response.end(JSON.stringify(request.url.includes('/check/')
      ? { chatExists: true, matches: true }
      : { chatExists: true, messages: {} }))
  })
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve))
  const { port } = server.address()
  try {
    const client = new ArchiveClient({ url: `http://127.0.0.1:${port}`, token: 'test-token' })
    await client.syncCheck('collection-one', {
      source: 'DeepSeek Harness', account: 'test-account', id: 'session-one', checkpoint: 'abc',
    })
    await client.syncManifest('collection-one', {
      source: 'DeepSeek Harness', account: 'test-account', id: 'session-one',
      messages: [], events: [], attachments: [],
    })
    assert.equal(requests[0].method, 'POST')
    assert.equal(requests[0].url, '/api/collector/check/collection-one')
    assert.equal(requests[0].auth, 'Bearer test-token')
    assert.equal(requests[0].body.checkpoint, 'abc')
    assert.equal(requests[1].url, '/api/collector/manifest/collection-one')
    assert.deepEqual(requests[1].body.messages, [])
  } finally {
    await new Promise(resolve => server.close(resolve))
  }
})

test('a matching server checkpoint skips history while still refreshing metadata', async () => {
  const archive = new CheckpointArchive()
  const item = session()
  const env = await fixture([item], { archive })
  try {
    await env.engine.scanAll()
    assert.equal(archive.ingestCalls.length, 1)
    const checks = archive.checkCalls
    item.title = 'Renamed after initial sync'
    await env.engine.scanAll()
    assert.equal(archive.checkCalls, checks + 1)
    assert.equal(archive.ingestCalls.length, 1)
    assert.equal(archive.chats.get('session-one').chat.title, 'Renamed after initial sync')
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('a changed checkpoint sends only missing message versions and technical events', async () => {
  const archive = new CheckpointArchive()
  const item = session()
  const env = await fixture([item], { archive })
  try {
    await env.engine.scanAll()
    const before = archive.ingestCalls.length
    item.events.push(
      {
        ...ASSISTANT,
        seq: 3,
        data: {
          ...ASSISTANT.data,
          message: {
            ...ASSISTANT.data.message,
            id: 'msg-assistant-two',
            source: { ...ASSISTANT.data.message.source, model: 'deepseek-reasoner' },
            content: [{ type: 'text', text: 'Second answer' }],
          },
        },
      },
      { type: 'session/note', seq: 4, time: 1700000004000, data: { text: 'note' } },
    )
    await env.engine.scanAll()
    assert.equal(archive.ingestCalls.length, before + 1)
    const call = archive.ingestCalls.at(-1)
    assert.deepEqual(call.messages.map(message => message.id), ['dsh-message:msg-assistant-two'])
    assert.deepEqual(call.events.map(event => event.id), ['dsh-event:4'])
    assert.equal(archive.chats.get('session-one').chat.model, 'deepseek-reasoner')
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('a changed message version is stored without resending unchanged history', async () => {
  const archive = new CheckpointArchive()
  const item = session()
  const env = await fixture([item], { archive })
  try {
    await env.engine.scanAll()
    const before = archive.ingestCalls.length
    item.events.push({
      ...USER,
      seq: 4,
      data: {
        ...USER.data,
        id: 'msg-user',
        content: [{ type: 'text', text: 'Changed first prompt' }],
      },
    })
    await env.engine.scanAll()
    assert.equal(archive.ingestCalls.length, before + 1)
    const call = archive.ingestCalls.at(-1)
    assert.deepEqual(call.messages.map(message => message.id), ['dsh-message:msg-user'])
    assert.equal(call.messages[0].text, 'Changed first prompt')
    assert.equal(archive.chats.get('session-one').versions.get('dsh-message:msg-user').size, 2)
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('raw message content changes under the same id are detected and sent selectively', async () => {
  const archive = new CheckpointArchive()
  const item = session()
  const env = await fixture([item], { archive })
  try {
    await env.engine.scanAll()
    const before = archive.ingestCalls.length
    const uploads = archive.uploads.length
    // Same message id and identical extracted text, but the original event
    // (which is stored in messages.raw) changed.
    item.events.push({
      ...USER,
      seq: 4,
      data: {
        ...USER.data,
        id: 'msg-user',
        content: [{ type: 'text', text: 'Find the horizon marker' }],
        changed: { detail: 'not represented in the extracted text' },
      },
    })
    await env.engine.scanAll()
    assert.equal(archive.ingestCalls.length, before + 1)
    const call = archive.ingestCalls.at(-1)
    assert.deepEqual(call.messages.map(message => message.id), ['dsh-message:msg-user'])
    assert.equal(call.messages[0].text, 'Find the horizon marker')
    assert.equal(call.events.length, 0)
    assert.equal(archive.chats.get('session-one').versions.get('dsh-message:msg-user').size, 2)
    assert.equal(archive.uploads.length, uploads)
    const after = archive.ingestCalls.length
    await env.engine.scanAll()
    assert.equal(archive.ingestCalls.length, after, 'the new version converges on the next reconciliation')
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('changed technical event payload under the same id is detected and sent selectively', async () => {
  const archive = new CheckpointArchive()
  const item = session()
  const env = await fixture([item], { archive })
  try {
    await env.engine.scanAll()
    const before = archive.ingestCalls.length
    item.events[2] = {
      ...TOOL_CALL,
      data: { ...TOOL_CALL.data, arguments: '{"path":"changed.txt"}' },
    }
    await env.engine.scanAll()
    assert.equal(archive.ingestCalls.length, before + 1)
    const call = archive.ingestCalls.at(-1)
    assert.deepEqual(call.messages, [])
    assert.deepEqual(call.events.map(event => event.id), ['dsh-event:2'])
    assert.equal(archive.chats.get('session-one').events.get('dsh-event:2').payload.data.arguments, '{"path":"changed.txt"}')
    const after = archive.ingestCalls.length
    await env.engine.scanAll()
    assert.equal(archive.ingestCalls.length, after, 'the changed event converges on the next reconciliation')
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('an archive without checkpoint routes falls back to full history', async () => {
  const archive = new LegacyCheckpointArchive()
  const env = await fixture([session()], { archive })
  try {
    await env.engine.scanAll()
    assert.equal(env.engine.checkpointSupported, false)
    assert.equal(archive.ingestCalls.length, 1)
    assert.equal(archive.chats.has('session-one'), true)
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('a session-local TypeError or HTTP 500 does not block another session', async () => {
  const archive = new SessionFailingArchive()
  archive.failures.set('session-type', new TypeError('local mapping failed'))
  archive.failures.set('session-http', new ArchiveError('archive_error', 'archive request failed'))
  const env = await fixture([
    session([TOOL_CALL], { ...HEADER, id: 'session-type' }),
    session([TOOL_CALL], { ...HEADER, id: 'session-http' }),
    session([TOOL_CALL], { ...HEADER, id: 'session-good' }),
  ], { archive })
  try {
    await env.engine.scanAll()
    assert.equal(archive.chats.has('session-good'), true)
    assert.equal(archive.chats.has('session-type'), false)
    assert.equal(archive.chats.has('session-http'), false)
    const errors = env.engine.sessionErrors().map(item => item.sessionId)
    assert.equal(errors.includes('session-type'), true)
    assert.equal(errors.includes('session-http'), true)
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('a manual reconciliation request made during a scan is not lost', async () => {
  const archive = new SlowArchive()
  const env = await fixture([session()], { archive })
  let listCalls = 0
  const original = env.source.listSessions.bind(env.source)
  env.source.listSessions = async () => {
    listCalls += 1
    return await original()
  }
  const started = new Promise(resolve => { archive.started = resolve })
  try {
    await env.engine.start()
    await started
    env.engine.scanNow()
    archive.release()
    assert.equal(await waitUntil(() => listCalls >= 2), true)
  } finally {
    await env.engine.stop()
    await env.cleanup()
  }
})

test('ambient legacy credentials are not imported after the secure store is authoritative', async () => {
  const ctx = {
    logger: { warn() {} },
    credentials: {
      async resolve(ref) {
        return ref === 'ALEXISH_ARCHIVE_DSH_READ_TOKEN'
          ? { value: 'ambient-read', source: 'env' }
          : undefined
      },
      async describe(ref) {
        return ref === 'ALEXISH_ARCHIVE_DSH_READ_TOKEN'
          ? { configured: true, source: 'env' }
          : { configured: false }
      },
      async unset() {},
    },
    get() { return undefined },
  }
  const tokens = memoryTokenStore()
  const manager = new Manager(ctx, managerConfig(), { tokenStore: tokens })
  try {
    await manager.loadTokens()
    assert.deepEqual(manager.tokens, { read: null, write: null })
    assert.equal(tokens.present, true)
    assert.equal(tokens.isRevoked('read'), true)
    assert.equal(manager.tokenError?.code, 'legacy_fallback_remaining')
  } finally {
    await manager.stop()
  }
})

test('concurrent token updates keep both changes', async () => {
  const ctx = {
    logger: { warn() {} },
    credentials: { async resolve() {}, async unset() {} },
    get() { return undefined },
  }
  const tokens = memoryTokenStore()
  const manager = new Manager(ctx, managerConfig({ archiveExecutable: '', syncEnabled: false }), {
    tokenStore: tokens,
  })
  try {
    await manager.loadTokens()
    const results = await Promise.all([
      manager.setToken('read', 'new-read'),
      manager.setToken('write', 'new-write'),
    ])
    assert.equal(results.every(result => result?.ok === true), true)
    assert.deepEqual(tokens.state, { read: 'new-read', write: 'new-write' })
    assert.deepEqual(manager.tokens, { read: 'new-read', write: 'new-write' })
  } finally {
    await manager.stop()
  }
})

test('a corrupt secure token file does not fall back to legacy credentials', {
  skip: process.platform !== 'win32', timeout: 30_000,
}, async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-token-corrupt-'))
  try {
    const file = path.join(root, 'tokens.json')
    await writeFile(file, '{broken', 'utf8')
    let resolves = 0
    const ctx = {
      logger: { warn() {} },
      credentials: {
        async resolve(ref) {
          resolves += 1
          return ref === 'ALEXISH_ARCHIVE_DSH_READ_TOKEN'
            ? { value: 'legacy-read', source: 'file' }
            : undefined
        },
        async describe() { return { configured: true, source: 'file' } },
        async unset() {},
      },
      get() { return undefined },
    }
    const manager = new Manager(ctx, managerConfig(), { tokenStore: new TokenStore(file) })
    try {
      await manager.loadTokens()
      assert.deepEqual(manager.tokens, { read: null, write: null })
      assert.equal(manager.tokenError?.code, 'token_store_invalid')
      assert.equal(resolves, 0)
    } finally {
      await manager.stop()
    }
  } finally {
    await rm(root, { recursive: true, force: true })
  }
})

test('removing a token prevents legacy revival after a restart', {
  skip: process.platform !== 'win32', timeout: 30_000,
}, async () => {
  const root = await mkdtemp(path.join(os.tmpdir(), 'alexish-token-revoke-'))
  try {
    const file = path.join(root, 'tokens.json')
    const legacy = {
      ALEXISH_ARCHIVE_DSH_READ_TOKEN: 'legacy-read',
      ALEXISH_ARCHIVE_DSH_WRITE_TOKEN: 'legacy-write',
    }
    const ctx = {
      logger: { warn() {} },
      credentials: {
        async resolve(ref) {
          return legacy[ref] ? { value: legacy[ref], source: 'file' } : undefined
        },
        async describe(ref) {
          return legacy[ref] ? { configured: true, source: 'file' } : { configured: false }
        },
        // Simulate a legacy entry that cannot be removed from the old store.
        async unset() {},
      },
      get() { return undefined },
    }
    const first = new Manager(ctx, managerConfig(), { tokenStore: new TokenStore(file) })
    const second = new Manager(ctx, managerConfig(), { tokenStore: new TokenStore(file) })
    try {
      await first.loadTokens()
      assert.deepEqual(first.tokens, { read: 'legacy-read', write: 'legacy-write' })
      await first.unsetToken('read')
      assert.equal(first.tokens.read, null)
      await second.loadTokens()
      assert.deepEqual(second.tokens, { read: null, write: 'legacy-write' })
      assert.equal(second.tokenInfo().read.configured, false)
    } finally {
      await second.stop()
      await first.stop()
    }
  } finally {
    await rm(root, { recursive: true, force: true })
  }
})
