/**
 * Integration check of the DSH synchronization engine against a real
 * Alexish Archive service. The caller starts a disposable archive with
 * `--headless` and passes its data directory:
 *
 *   node tests/dsh-archive-integration.mjs <archive-data-directory>
 *
 * The test creates its own owner-side profiles, writes one synthetic DSH
 * session and one memory record, then checks the agent API used by MCP.
 */
import assert from 'node:assert/strict'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'
import { ArchiveClient, normalizeArchiveUrl } from '../integrations/deepseek-harness/lib/archive-client.js'
import { StateStore } from '../integrations/deepseek-harness/lib/state.js'
import { SyncEngine } from '../integrations/deepseek-harness/lib/sync.js'

const dataDir = process.argv[2]
if (!dataDir) {
  console.error('usage: node tests/dsh-archive-integration.mjs <archive-data-directory>')
  process.exit(2)
}

const suffix = `${Date.now()}-${Math.random().toString(16).slice(2, 8)}`
const marker = `integration-horizon-${suffix}`
const memoryMarker = `integration-memory-${suffix}`
const account = `test-account-${suffix}`
const sessionId = `dsh-session-${suffix}`
const createdAt = Date.parse('2026-12-15T10:00:00Z')
const baseTime = 1700000000000
const log = name => console.log(`PASS ${name}`)
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms))
async function waitUntil(predicate, timeoutMs = 1000) {
  const started = Date.now()
  while (Date.now() - started < timeoutMs) {
    if (await predicate()) return true
    await sleep(10)
  }
  return false
}

const ownerFile = await readFile(path.join(dataDir, 'owner-open.url'), 'utf8')
const ownerUrl = new URL(ownerFile.split(/\r?\n/).find(line => line.startsWith('URL=')).slice(4))
const ownerToken = ownerUrl.hash.replace(/^#token=/, '')
if (!ownerToken) throw new Error('owner token is missing from owner-open.url')
const base = ownerUrl.origin
const health = await fetch(`${base}/healthz`)
assert.equal(health.status, 200, 'test archive is not running')
const login = await fetch(`${base}/api/session`, {
  method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ token: ownerToken }),
})
assert.equal(login.status, 200, 'owner login failed')
const cookies = typeof login.headers.getSetCookie === 'function'
  ? login.headers.getSetCookie()
  : [login.headers.get('set-cookie')].filter(Boolean)
const cookie = cookies.map(value => value.split(';')[0]).join('; ')
assert.ok(cookie.includes('archive-session='), 'owner session cookie is missing')

async function ownerFetch(route, options = {}) {
  const method = options.method ?? 'GET'
  const headers = { cookie, ...(method === 'GET' ? {} : { 'x-archive-ui': '1' }), ...(options.headers ?? {}) }
  if (options.body !== undefined && !headers['content-type']) headers['content-type'] = 'application/json'
  return await fetch(`${base}${route}`, { ...options, method, headers })
}

async function json(response, name) {
  const text = await response.text()
  if (!response.ok) throw new Error(`${name}: HTTP ${response.status}: ${text.slice(0, 300)}`)
  return text.length === 0 ? null : JSON.parse(text)
}

async function createProfile(name, kind, readCollections, writeCollection) {
  const response = await ownerFetch('/api/profiles', {
    method: 'POST', body: JSON.stringify({ name, kind, readCollections, writeCollection }),
  })
  const value = await json(response, 'create profile')
  assert.ok(value?.token, `${name} token is missing`)
  return value
}

let stateRoot
try {
  const collections = await json(await ownerFetch('/api/collections'), 'collections')
  const collection = collections.find(item => item.name === 'DeepSeek Harness')
  assert.ok(collection, 'DeepSeek Harness collection is missing')
  log('archive exposes the DeepSeek Harness collection')

  const collector = await createProfile(`DSH test collector ${suffix}`, 'collector', [], collection.id)
  const agent = await createProfile(`DSH test agent ${suffix}`, 'agent', [collection.id], null)
  log('collector and agent profiles are created')
  const agentHeaders = { authorization: `Bearer ${agent.token}` }
  async function agentJson(route) {
    const response = await fetch(`${base}${route}`, { headers: agentHeaders })
    return await json(response, route)
  }

  const memory = await fetch(`${base}/api/memories`, {
    method: 'POST', headers: { cookie, 'x-archive-ui': '1', 'content-type': 'application/json' },
    body: JSON.stringify({
      source: 'DeepSeek Harness', account: `test-memory-${suffix}`, id: `memory-${suffix}`,
      kind: 'memory', text: memoryMarker,
    }),
  })
  assert.equal(memory.status, 200, 'memory record could not be created')
  const memories = await json(await ownerFetch('/api/memories'), 'memories')
  const record = memories.find(item => item.external_id === `memory-${suffix}`)
  assert.ok(record?.id, 'memory record was not listed')
  const access = await ownerFetch(`/api/memories/${record.id}/access`, {
    method: 'POST', body: JSON.stringify({ allowed: true }),
  })
  assert.equal(access.status, 200, 'memory access could not be enabled')
  const agentMemory = await agentJson(`/api/agent/memories?q=${encodeURIComponent(memoryMarker)}&literal=true&limit=50`)
  assert.ok(agentMemory.some(item => item.text.includes(memoryMarker)), 'agent memory search did not find the record')
  log('agent memory search respects owner-enabled access')

  const imageBytes = Buffer.from('fake-image-content:image-integration')
  const fileBytes = Buffer.concat([Buffer.alloc(1_500_000, 7), Buffer.alloc(1_000_000, 9)])
  const header = { id: sessionId, createdAt, cwd: 'C:\\test-work', agentPreset: 'standard' }
  const sessions = [{
    id: sessionId, header, title: `Integration DSH session ${suffix}`,
    events: [
      {
        type: 'user/message', seq: 0, time: baseTime,
        data: { id: `user-${suffix}`, role: 'user', source: { kind: 'user' }, content: [
          { type: 'text', text: `Find ${marker}` },
          { type: 'image', attachment: { attachmentId: 'image-integration', mediaType: 'image/png', bytes: imageBytes.length, width: 2, height: 2, name: 'diagram.png' } },
        ] },
      },
      {
        type: 'assistant/message', seq: 1, time: baseTime + 1000,
        data: { turn: 1, step: 1, stream: [], message: { id: `assistant-${suffix}`, role: 'assistant', source: { kind: 'model', provider: 'deepseek', model: 'deepseek-test-model' }, content: [
          { type: 'reasoning', text: 'Check the integration marker' },
          { type: 'text', text: `The marker ${marker} is recorded.` },
        ] } },
      },
      { type: 'tool/call', seq: 2, time: baseTime + 2000, data: { turn: 1, step: 1, callId: 'call-one', name: 'read', arguments: '{"path":"file.txt"}' } },
      {
        type: 'user/message', seq: 3, time: baseTime + 3000,
        data: { id: `file-user-${suffix}`, role: 'user', source: { kind: 'user' }, content: [
          { type: 'text', text: 'Here is the large file' },
          { type: 'file', attachment: { attachmentId: 'file-integration', name: 'large.bin', bytes: fileBytes.length } },
        ] },
      },
      {
        type: 'assistant/message', seq: 4, time: baseTime + 4000,
        data: { turn: 1, step: 2, stream: [], message: { id: `assistant-two-${suffix}`, role: 'assistant', source: { kind: 'model', provider: 'deepseek', model: 'deepseek-test-model' }, content: [
          { type: 'text', text: 'The large file is preserved.' },
        ] } },
      },
    ],
  }]

  const source = {
    async listSessions() { return sessions.map(item => ({ id: item.id, header: item.header })) },
    async readSession(id) {
      const item = sessions.find(entry => entry.id === id)
      if (!item) throw new Error('session not found')
      return { header: item.header, events: item.events }
    },
    async readTitle(id) { return { title: sessions.find(entry => entry.id === id)?.title } },
  }
  let imageReads = 0
  let fileReads = 0
  const attachments = {
    async readImage() { imageReads += 1; return imageBytes },
    readFileStream() {
      fileReads += 1
      return (async function* () { yield fileBytes.subarray(0, 1_500_000); yield fileBytes.subarray(1_500_000) })()
    },
  }
  stateRoot = await mkdtemp(path.join(os.tmpdir(), 'alexish-dsh-integration-'))
  const stateFile = path.join(stateRoot, 'state.json')
  const engine = new SyncEngine({
    config: { account, collection: 'DeepSeek Harness', includeSubagents: true, targetKey: `${normalizeArchiveUrl(base)}|${account}|DeepSeek Harness` },
    state: new StateStore(stateFile),
    client: new ArchiveClient({ url: base, token: collector.token }),
    source, attachments, logger: { warn() {} },
  })
  await engine.scanAll()
  log('existing DSH session is imported')
  assert.equal(imageReads, 1)
  assert.equal(fileReads, 1)

  const chats = await agentJson('/api/agent/chats?limit=200')
  const summary = chats.find(item => item.external_id === sessionId)
  assert.ok(summary, 'imported chat is missing from the agent list')
  assert.equal(summary.title, `Integration DSH session ${suffix}`)
  assert.equal(summary.account, account)
  assert.equal(summary.model, 'deepseek-test-model')
  assert.equal(new Date(summary.created_at).toISOString(), new Date(createdAt).toISOString())
  const detail = await agentJson(`/api/agent/chats/${summary.id}?limit=200&eventLimit=200`)
  assert.equal(detail.messages.length, 4)
  assert.equal(detail.events.length, 2)
  assert.ok(detail.messages.find(item => item.text.includes(marker)), 'message text is missing')
  const image = detail.messages.flatMap(item => item.attachments ?? []).find(item => item.name === 'diagram.png')
  const file = detail.messages.flatMap(item => item.attachments ?? []).find(item => item.name === 'large.bin')
  assert.ok(image, 'image attachment is missing')
  assert.equal(image.size, imageBytes.length)
  assert.ok(file, 'large file attachment is missing')
  assert.equal(file.size, fileBytes.length)
  log('chat messages, technical events, createdAt and chunked attachments are preserved')

  const search = await agentJson(`/api/agent/search?q=${encodeURIComponent(marker)}&mode=literal&limit=50`)
  assert.ok(search.length > 0, 'agent search did not find the session text')
  log('agent text search finds the imported session')

  const unchanged = new SyncEngine({
    config: { account, collection: 'DeepSeek Harness', includeSubagents: true, targetKey: `${normalizeArchiveUrl(base)}|${account}|DeepSeek Harness` },
    state: new StateStore(stateFile),
    client: new ArchiveClient({ url: base, token: collector.token }),
    source, attachments, logger: { warn() {} },
  })
  await unchanged.scanAll()
  const afterRepeat = await agentJson(`/api/agent/chats/${summary.id}?limit=200&eventLimit=200`)
  assert.equal(afterRepeat.messages.length, 4)
  assert.equal(afterRepeat.events.length, 2)
  assert.equal(imageReads, 1)
  assert.equal(fileReads, 1)
  log('repeat synchronization creates no duplicates and reuses saved attachments')

  sessions[0].events.push({
    type: 'user/message', seq: 5, time: baseTime + 5000,
    data: { id: `follow-up-${suffix}`, role: 'user', source: { kind: 'user' }, content: [
      { type: 'text', text: `Follow-up ${marker}` },
    ] },
  })
  const incremental = new SyncEngine({
    config: { account, collection: 'DeepSeek Harness', includeSubagents: true, targetKey: `${normalizeArchiveUrl(base)}|${account}|DeepSeek Harness` },
    state: new StateStore(stateFile),
    client: new ArchiveClient({ url: base, token: collector.token }),
    source, attachments, logger: { warn() {} },
  })
  await incremental.scanAll()
  const afterNew = await agentJson(`/api/agent/chats/${summary.id}?limit=200&eventLimit=200`)
  assert.equal(afterNew.messages.length, 5)
  assert.equal(afterNew.events.length, 2)
  log('new events are appended after a restart')

  const refreshSessionId = `refresh-${suffix}`
  const refreshSession = {
    id: refreshSessionId,
    header: { id: refreshSessionId, createdAt, cwd: 'C:\\test-work', agentPreset: 'standard' },
    events: [{
      type: 'tool/call', seq: 0, time: baseTime + 2000,
      data: { turn: 1, step: 1, callId: 'refresh-call', name: 'read', arguments: '{}' },
    }],
  }
  sessions.push(refreshSession)
  await incremental.scanAll()
  let summaries = await agentJson('/api/agent/chats?limit=200')
  let refreshSummary = summaries.find(item => item.external_id === refreshSessionId)
  assert.ok(refreshSummary, 'session created before its title and model were known is missing')
  assert.equal(refreshSummary.title, 'DeepSeek Harness refresh-')
  assert.equal(refreshSummary.model, null)

  refreshSession.title = 'Refresh after first event'
  refreshSession.events.push(
    {
      type: 'user/message', seq: 1, time: baseTime + 3000,
      data: { id: `refresh-user-${suffix}`, role: 'user', source: { kind: 'user' }, content: [{ type: 'text', text: 'Later prompt' }] },
    },
    {
      type: 'assistant/message', seq: 2, time: baseTime + 4000,
      data: {
        turn: 1, step: 2, stream: [],
        message: {
          id: `refresh-assistant-${suffix}`, role: 'assistant',
          source: { kind: 'model', provider: 'deepseek', model: 'deepseek-test-model' },
          content: [{ type: 'text', text: 'Later answer' }],
        },
      },
    },
  )
  await incremental.scanAll()
  summaries = await agentJson('/api/agent/chats?limit=200')
  refreshSummary = summaries.find(item => item.external_id === refreshSessionId)
  assert.equal(refreshSummary.title, 'Refresh after first event')
  assert.equal(refreshSummary.model, 'deepseek-test-model')
  const refreshDetail = await agentJson(`/api/agent/chats/${refreshSummary.id}?limit=200&eventLimit=200`)
  assert.equal(refreshDetail.messages.length, 2)
  log('title and model are refreshed after the first event')

  const rename = await ownerFetch(`/api/chats/${refreshSummary.id}/rename`, {
    method: 'POST', body: JSON.stringify({ text: 'Owner title', expectedVersion: refreshSummary.title_version }),
  })
  assert.equal(rename.status, 200, 'owner title edit failed')
  refreshSession.title = 'Source title after owner edit'
  await incremental.scanAll()
  summaries = await agentJson('/api/agent/chats?limit=200')
  refreshSummary = summaries.find(item => item.external_id === refreshSessionId)
  assert.equal(refreshSummary.title, 'Owner title')
  log('source refresh does not overwrite an owner title edit')

  const isolationBadId = `isolation-bad-${suffix}`
  const isolationGoodId = `isolation-good-${suffix}`
  let badAvailable = false
  const isolationAttachments = {
    async readImage(ref) {
      if (ref.attachmentId === 'isolation-bad-image' && !badAvailable) throw new Error('temporarily missing')
      return Buffer.from(`image:${ref.attachmentId}`)
    },
    readFileStream() { throw new Error('unexpected file attachment in isolation fixture') },
  }
  const imageEvent = (id, seq, attachmentId, name) => ({
    type: 'user/message', seq, time: baseTime + seq * 1000,
    data: {
      id, role: 'user', source: { kind: 'user' },
      content: [
        { type: 'text', text: 'Image isolation fixture' },
        { type: 'image', attachment: { attachmentId, mediaType: 'image/png', bytes: 1, width: 1, height: 1, name } },
      ],
    },
  })
  const isolationSessions = [
    {
      id: isolationBadId, title: 'Isolation bad',
      header: { id: isolationBadId, createdAt: baseTime, cwd: 'C:\\test-work', agentPreset: 'standard' },
      events: [imageEvent(`isolation-bad-user-${suffix}`, 0, 'isolation-bad-image', 'bad.png')],
    },
    {
      id: isolationGoodId, title: 'Isolation good',
      header: { id: isolationGoodId, createdAt: baseTime, cwd: 'C:\\test-work', agentPreset: 'standard' },
      events: [imageEvent(`isolation-good-user-${suffix}`, 0, 'isolation-good-image', 'good.png')],
    },
  ]
  const isolationSource = {
    async listSessions() { return isolationSessions.map(item => ({ id: item.id, header: item.header })) },
    async readSession(id) {
      const item = isolationSessions.find(entry => entry.id === id)
      if (!item) throw new Error('session not found')
      return { header: item.header, events: item.events }
    },
    async readTitle(id) { return { title: isolationSessions.find(entry => entry.id === id)?.title } },
  }
  const isolationEngine = new SyncEngine({
    config: {
      account, collection: 'DeepSeek Harness', includeSubagents: true,
      targetKey: `${normalizeArchiveUrl(base)}|${account}|DeepSeek Harness`,
      options: { retryBaseMs: 50, retryMaxMs: 100, reconcileIntervalMs: 60_000 },
    },
    state: new StateStore(path.join(stateRoot, 'isolation-state.json')),
    client: new ArchiveClient({ url: base, token: collector.token }),
    source: isolationSource, attachments: isolationAttachments, logger: { warn() {} },
  })
  try {
    await isolationEngine.start()
    assert.equal(await waitUntil(async () => {
      const list = await agentJson('/api/agent/chats?limit=200')
      return list.some(item => item.external_id === isolationGoodId)
    }), true, 'the healthy session was not imported while another attachment was unavailable')
    assert.equal(isolationEngine.sessionErrors().some(item => item.sessionId === isolationBadId), true)
    badAvailable = true
    assert.equal(await waitUntil(async () => {
      const list = await agentJson('/api/agent/chats?limit=200')
      const summary = list.find(item => item.external_id === isolationBadId)
      if (!summary) return false
      const detail = await agentJson(`/api/agent/chats/${summary.id}?limit=200&eventLimit=200`)
      return detail.messages.some(message => (message.attachments ?? []).some(item => item.name === 'bad.png'))
    }, 3000), true, 'the failed session was not retried after the attachment became available')
    assert.equal(await waitUntil(() => isolationEngine.sessionErrors().length === 0, 3000), true)
    log('a missing attachment does not block other sessions and is retried independently')
  } finally {
    await isolationEngine.stop()
  }

  console.log(JSON.stringify({ ok: true, sessionId, chatId: summary.id, collectorProfile: collector.id, agentProfile: agent.id }))
} finally {
  if (stateRoot) await rm(stateRoot, { recursive: true, force: true }).catch(() => {})
}
