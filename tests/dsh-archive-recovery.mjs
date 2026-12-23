/**
 * Reproduces the archive rollback scenario from the DSH integration review:
 * the plugin keeps its local cursor, an older archive snapshot is started on
 * the same address, and a full reconciliation must restore the missing history.
 *
 *   node tests/dsh-archive-recovery.mjs <dotnet.exe> <Alexish.Archive.dll> <postgres-bin> <temporary-directory>
 *
 * The script starts and stops its own disposable archives. It does not use a
 * working archive, a working DSH profile or personal credentials.
 */
import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { cp, mkdir, readFile, rm } from 'node:fs/promises'
import path from 'node:path'
import { ArchiveClient } from '../integrations/deepseek-harness/lib/archive-client.js'
import { StateStore } from '../integrations/deepseek-harness/lib/state.js'
import { SyncEngine } from '../integrations/deepseek-harness/lib/sync.js'

const [dotnet, archiveDll, pgBin, tempRoot] = process.argv.slice(2)
if (!dotnet || !archiveDll || !pgBin || !tempRoot) {
  console.error('usage: node tests/dsh-archive-recovery.mjs <dotnet.exe> <Alexish.Archive.dll> <postgres-bin> <temporary-directory>')
  process.exit(2)
}

const currentDir = path.join(tempRoot, 'recovery-current')
const backupDir = path.join(tempRoot, 'recovery-backup')
const stateFile = path.join(tempRoot, 'recovery-state.json')
const suffix = `${Date.now()}-${Math.random().toString(16).slice(2, 8)}`
const sessionId = `recovery-${suffix}`
const sessionTitle = `Recovery DSH session ${suffix}`
const account = `recovery-account-${suffix}`
const baseTime = 1700000000000
const createdAt = Date.parse('2026-12-15T10:00:00Z')
const log = name => console.log(`PASS ${name}`)
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms))

async function readJson(file) {
  try { return JSON.parse(await readFile(file, 'utf8')) } catch { return null }
}

async function readOwner(dataDir) {
  const text = await readFile(path.join(dataDir, 'owner-open.url'), 'utf8')
  const line = text.split(/\r?\n/).find(item => item.startsWith('URL='))
  if (!line) throw new Error('owner-open.url has no URL')
  const url = new URL(line.slice(4).trim())
  const token = url.hash.replace(/^#token=/, '')
  if (!token) throw new Error('owner token is missing')
  return { base: url.origin, token }
}

async function login(base, token) {
  const response = await fetch(`${base}/api/session`, {
    method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ token }),
  })
  assert.equal(response.status, 200, 'owner login failed')
  const cookies = typeof response.headers.getSetCookie === 'function'
    ? response.headers.getSetCookie()
    : [response.headers.get('set-cookie')].filter(Boolean)
  const cookie = cookies.map(value => value.split(';')[0]).join('; ')
  assert.ok(cookie.includes('archive-session='), 'owner session cookie is missing')
  return cookie
}

function ownerFetch(base, cookie, route, options = {}) {
  const method = options.method ?? 'GET'
  const headers = { cookie, ...(method === 'GET' ? {} : { 'x-archive-ui': '1' }), ...(options.headers ?? {}) }
  if (options.body !== undefined && !headers['content-type']) headers['content-type'] = 'application/json'
  return fetch(`${base}${route}`, { ...options, method, headers })
}

async function ownerJson(base, cookie, route, options = {}) {
  const response = await ownerFetch(base, cookie, route, options)
  const text = await response.text()
  if (!response.ok) throw new Error(`${route}: HTTP ${response.status}: ${text.slice(0, 300)}`)
  return text.length === 0 ? null : JSON.parse(text)
}

async function startArchive(dataDir) {
  const child = spawn(dotnet, [archiveDll, '--headless', '--no-collector', '--data', dataDir, '--pg-bin', pgBin], {
    stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true,
  })
  let stderr = ''
  child.stderr.on('data', chunk => { stderr = (stderr + chunk.toString()).slice(-8000) })
  let exited = false
  let exitCode = null
  const exit = new Promise(resolve => child.once('exit', code => {
    exited = true
    exitCode = code
    resolve(code)
  }))
  let base = null
  for (let attempt = 0; attempt < 300; attempt += 1) {
    if (exited) throw new Error(`archive exited before startup (${exitCode}): ${stderr}`)
    const instance = await readJson(path.join(dataDir, 'instance.json'))
    if (typeof instance?.url === 'string') {
      try {
        const health = await fetch(`${instance.url}/healthz`, { signal: AbortSignal.timeout(1000) })
        if (health.ok) {
          base = instance.url
          break
        }
      } catch {}
    }
    await sleep(100)
  }
  if (!base) {
    try { child.kill() } catch {}
    throw new Error(`archive did not start: ${stderr}`)
  }
  return { child, base, exit, stderr: () => stderr, get exited() { return exited } }
}

async function stopArchive(proc, dataDir) {
  if (!proc || proc.exited) return
  try {
    const owner = await readOwner(dataDir)
    const cookie = await login(owner.base, owner.token)
    await fetch(`${owner.base}/api/shutdown`, { method: 'POST', headers: { cookie, 'x-archive-ui': '1' } })
  } catch {}
  await Promise.race([proc.exit, sleep(15_000)])
  if (!proc.exited) {
    try { proc.child.kill() } catch {}
    await Promise.race([proc.exit, sleep(5_000)])
  }
  if (!proc.exited) throw new Error(`archive did not stop: ${proc.stderr()}`)
}

const user = (seq, text) => ({
  type: 'user/message', seq, time: baseTime + seq * 1000,
  data: { id: `recovery-user-${suffix}-${seq}`, role: 'user', source: { kind: 'user' }, content: [{ type: 'text', text }] },
})
const assistant = (seq, text) => ({
  type: 'assistant/message', seq, time: baseTime + seq * 1000,
  data: {
    turn: 1, step: seq, stream: [],
    message: {
      id: `recovery-assistant-${suffix}-${seq}`, role: 'assistant',
      source: { kind: 'model', provider: 'deepseek', model: 'deepseek-recovery-model' },
      content: [{ type: 'text', text }],
    },
  },
})
const toolCall = (seq) => ({
  type: 'tool/call', seq, time: baseTime + seq * 1000,
  data: { turn: 1, step: 1, callId: `recovery-call-${suffix}`, name: 'read', arguments: '{}' },
})

const header = { id: sessionId, createdAt, cwd: 'C:\\test-work', agentPreset: 'standard' }
const session = {
  id: sessionId,
  header,
  title: sessionTitle,
  events: [user(0, 'Initial prompt'), assistant(1, 'Initial answer'), toolCall(2)],
}
const source = {
  async listSessions() { return [{ id: session.id, header: session.header }] },
  async readSession(id) {
    if (id !== session.id) throw new Error('session not found')
    return { header: session.header, events: session.events }
  },
  async readTitle(id) { return id === session.id ? { title: session.title } : undefined },
}
const attachments = {
  async readImage() { throw new Error('no image expected in recovery fixture') },
  readFileStream() { throw new Error('no file expected in recovery fixture') },
}

async function agentJson(base, token, route) {
  const response = await fetch(`${base}${route}`, { headers: { authorization: `Bearer ${token}` } })
  const text = await response.text()
  if (!response.ok) throw new Error(`${route}: HTTP ${response.status}: ${text.slice(0, 300)}`)
  return text.length === 0 ? null : JSON.parse(text)
}

async function chatState(base, agentToken) {
  const summaries = await agentJson(base, agentToken, '/api/agent/chats?limit=200')
  const summary = summaries.find(item => item.external_id === sessionId)
  if (!summary) return { summary: null, messages: 0, events: 0 }
  const detail = await agentJson(base, agentToken, `/api/agent/chats/${summary.id}?limit=200&eventLimit=200`)
  return { summary, messages: detail.messages.length, events: detail.events.length }
}

async function sync(base, token, targetKey) {
  const engine = new SyncEngine({
    config: { account, collection: 'DeepSeek Harness', includeSubagents: true, targetKey },
    state: new StateStore(stateFile),
    client: new ArchiveClient({ url: base, token }),
    source, attachments, logger: { warn() {} },
  })
  await engine.scanAll()
  await engine.stop()
}

let current = null
let backup = null
try {
  await mkdir(tempRoot, { recursive: true })
  await rm(currentDir, { recursive: true, force: true })
  await rm(backupDir, { recursive: true, force: true })
  await rm(stateFile, { force: true })

  current = await startArchive(currentDir)
  const firstBase = current.base
  log('disposable archive starts')
  const firstOwner = await readOwner(currentDir)
  const cookie = await login(firstBase, firstOwner.token)
  const collections = await ownerJson(firstBase, cookie, '/api/collections')
  const collection = collections.find(item => item.name === 'DeepSeek Harness')
  assert.ok(collection, 'DeepSeek Harness collection is missing')
  const createProfile = async (name, kind, readCollections, writeCollection) => {
    const value = await ownerJson(firstBase, cookie, '/api/profiles', {
      method: 'POST', body: JSON.stringify({ name, kind, readCollections, writeCollection }),
    })
    assert.ok(value?.token, `${name} token is missing`)
    return value
  }
  const collector = await createProfile(`DSH recovery collector ${suffix}`, 'collector', [], collection.id)
  const agent = await createProfile(`DSH recovery agent ${suffix}`, 'agent', [collection.id], null)
  log('collector and agent profiles are created')

  const targetKey = `${firstBase}|${account}|DeepSeek Harness`
  await sync(firstBase, collector.token, targetKey)
  let state = await chatState(firstBase, agent.token)
  assert.equal(state.messages, 2)
  assert.equal(state.events, 2)
  log('initial history is saved')

  await stopArchive(current, currentDir)
  current = null
  await cp(currentDir, backupDir, { recursive: true })
  log('older archive snapshot is copied')

  current = await startArchive(currentDir)
  assert.equal(current.base, firstBase, 'the archive address must survive its restart')
  session.events.push(user(3, 'Later prompt'), assistant(4, 'Later answer'))
  await sync(current.base, collector.token, targetKey)
  state = await chatState(current.base, agent.token)
  assert.equal(state.messages, 4)
  assert.equal(state.events, 2)
  log('new history is saved after restart')

  await stopArchive(current, currentDir)
  current = null
  backup = await startArchive(backupDir)
  assert.equal(backup.base, firstBase, 'the restored snapshot must use the same address')
  state = await chatState(backup.base, agent.token)
  assert.equal(state.messages, 2, 'the restored snapshot is older than the local cursor')
  assert.equal(state.events, 2)
  log('older archive snapshot is running at the same address')

  const savedState = await readJson(stateFile)
  assert.equal(savedState.target, targetKey, 'the local cursor target must not change')
  assert.equal(savedState.sessions[sessionId]?.lastSeq, 4, 'the local cursor is still ahead of the restored archive')
  await sync(backup.base, collector.token, targetKey)
  state = await chatState(backup.base, agent.token)
  assert.equal(state.messages, 4)
  assert.equal(state.events, 2)
  log('full reconciliation restores history without a local cursor reset')

  console.log(JSON.stringify({ ok: true, base: firstBase, sessionId, chatId: state.summary.id, collectorProfile: collector.id, agentProfile: agent.id }))
} finally {
  if (current) await stopArchive(current, currentDir).catch(() => {})
  if (backup) await stopArchive(backup, backupDir).catch(() => {})
  await rm(currentDir, { recursive: true, force: true }).catch(() => {})
  await rm(backupDir, { recursive: true, force: true }).catch(() => {})
  await rm(stateFile, { force: true }).catch(() => {})
}
