/**
 * Exercises the archive's existing stdio MCP bridge against a disposable
 * archive that already contains at least one DeepSeek Harness chat.
 *
 *   node tests/dsh-mcp-integration.mjs <archive-data-directory> <Alexish.Archive.dll> <dotnet.exe>
 *
 * The bridge is the same program the DSH plugin registers through
 * `ctx.mcpManager.register()`.
 */
import assert from 'node:assert/strict'
import { spawn } from 'node:child_process'
import { readFile } from 'node:fs/promises'
import path from 'node:path'
import readline from 'node:readline'

const [dataDir, archiveDll, dotnet] = process.argv.slice(2)
if (!dataDir || !archiveDll || !dotnet) {
  console.error('usage: node tests/dsh-mcp-integration.mjs <archive-data-directory> <Alexish.Archive.dll> <dotnet.exe>')
  process.exit(2)
}
const suffix = `${Date.now()}-${Math.random().toString(16).slice(2, 8)}`
const memoryMarker = `mcp-memory-${suffix}`
const log = name => console.log(`PASS ${name}`)

const ownerFile = await readFile(path.join(dataDir, 'owner-open.url'), 'utf8')
const ownerUrl = new URL(ownerFile.split(/\r?\n/).find(line => line.startsWith('URL=')).slice(4))
const ownerToken = ownerUrl.hash.replace(/^#token=/, '')
assert.ok(ownerToken, 'owner token is missing')
const base = ownerUrl.origin
const login = await fetch(`${base}/api/session`, {
  method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ token: ownerToken }),
})
assert.equal(login.status, 200, 'owner login failed')
const cookies = typeof login.headers.getSetCookie === 'function'
  ? login.headers.getSetCookie()
  : [login.headers.get('set-cookie')].filter(Boolean)
const cookie = cookies.map(value => value.split(';')[0]).join('; ')

async function owner(route, options = {}) {
  const method = options.method ?? 'GET'
  const headers = { cookie, ...(method === 'GET' ? {} : { 'x-archive-ui': '1' }), ...(options.headers ?? {}) }
  if (options.body !== undefined && !headers['content-type']) headers['content-type'] = 'application/json'
  return await fetch(`${base}${route}`, { ...options, method, headers })
}

async function ownerJson(route, options = {}) {
  const response = await owner(route, options)
  const text = await response.text()
  if (!response.ok) throw new Error(`${route}: HTTP ${response.status}: ${text.slice(0, 300)}`)
  return text.length === 0 ? null : JSON.parse(text)
}

const collections = await ownerJson('/api/collections')
const collection = collections.find(item => item.name === 'DeepSeek Harness')
assert.ok(collection, 'DeepSeek Harness collection is missing')
const chats = await ownerJson('/api/chats?limit=200')
const chat = chats.find(item => item.source === 'DeepSeek Harness') ?? null
assert.ok(chat, 'the archive has no DeepSeek Harness chat; run dsh-archive-integration.mjs first')

const profile = await ownerJson('/api/profiles', {
  method: 'POST', body: JSON.stringify({
    name: `DSH MCP agent ${suffix}`, kind: 'agent', readCollections: [collection.id], writeCollection: null,
  }),
})
assert.ok(profile?.token, 'agent token is missing')

const memoryResponse = await owner('/api/memories', {
  method: 'POST', body: JSON.stringify({
    source: 'DeepSeek Harness', account: `mcp-memory-${suffix}`, id: `memory-${suffix}`,
    kind: 'memory', text: memoryMarker,
  }),
})
assert.equal(memoryResponse.status, 200, 'memory record could not be created')
const memories = await ownerJson('/api/memories')
const memory = memories.find(item => item.external_id === `memory-${suffix}`)
assert.ok(memory?.id, 'memory record is not listed')
assert.equal((await owner(`/api/memories/${memory.id}/access`, {
  method: 'POST', body: JSON.stringify({ allowed: true }),
})).status, 200, 'memory access could not be enabled')

const project = await ownerJson('/api/workspace/projects', {
  method: 'POST', body: JSON.stringify({ name: `DSH MCP project ${suffix}`, description: null, expectedVersion: null }),
})
assert.ok(project?.id, 'project was not created')
const library = await ownerJson('/api/workspace/libraries', {
  method: 'POST', body: JSON.stringify({ name: `DSH MCP library ${suffix}`, kind: 'manual', expectedVersion: null }),
})
assert.ok(library?.id, 'library was not created')
assert.ok((await owner(`/api/workspace/projects/${project.id}/links`, {
  method: 'PUT', body: JSON.stringify({ items: [{ entity: 'chat', id: chat.id }], included: true }),
})).ok, 'chat could not be linked to the project')
assert.ok((await owner(`/api/workspace/libraries/${library.id}/links`, {
  method: 'PUT', body: JSON.stringify({ items: [{ entity: 'memory', id: memory.id }], included: true }),
})).ok, 'memory could not be linked to the library')
assert.ok((await owner(`/api/profiles/${profile.id}/projects`, {
  method: 'PUT', body: JSON.stringify({ projects: [project.id] }),
})).ok, 'project grant could not be saved')
assert.ok((await owner(`/api/profiles/${profile.id}/libraries`, {
  method: 'PUT', body: JSON.stringify({ libraries: [library.id] }),
})).ok, 'library grant could not be saved')

const child = spawn(dotnet, [archiveDll, '--mcp'], {
  env: { ...process.env, ALEXISH_ARCHIVE_URL: base, ALEXISH_ARCHIVE_TOKEN: profile.token },
  stdio: ['pipe', 'pipe', 'pipe'],
  windowsHide: true,
})
let stderr = ''
child.stderr.on('data', chunk => { stderr += chunk.toString() })
let nextId = 1
const pending = new Map()
const lines = readline.createInterface({ input: child.stdout })
lines.on('line', line => {
  let message
  try { message = JSON.parse(line) } catch { return }
  if (message.id === undefined) return
  const waiter = pending.get(message.id)
  if (!waiter) return
  pending.delete(message.id)
  if (message.error) waiter.reject(new Error(`${message.error.code}: ${message.error.message}`))
  else waiter.resolve(message.result)
})
const exit = new Promise(resolve => child.once('exit', code => resolve(code)))

function rpc(method, params, timeoutMs = 20_000) {
  const id = nextId++
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      pending.delete(id)
      reject(new Error(`MCP call ${method} timed out`))
    }, timeoutMs)
    pending.set(id, {
      resolve: value => { clearTimeout(timer); resolve(value) },
      reject: error => { clearTimeout(timer); reject(error) },
    })
    child.stdin.write(`${JSON.stringify({ jsonrpc: '2.0', id, method, params })}\n`)
  })
}

async function tool(name, args = {}) {
  const result = await rpc('tools/call', { name, arguments: args })
  assert.equal(result?.isError, false, `${name} returned an MCP error`)
  const text = result.content?.find(part => part.type === 'text')?.text ?? ''
  return text.length === 0 ? null : JSON.parse(text)
}

let exitCode = null
try {
  await rpc('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'dsh-mcp-integration', version: '1' } })
  const listed = await rpc('tools/list', {})
  const names = listed.tools.map(item => item.name)
  assert.equal(names.length, 12, 'MCP should expose the complete archive tool set')
  for (const required of [
    'archive_collections', 'archive_chats', 'archive_chat', 'archive_search', 'archive_memory',
    'archive_projects', 'archive_project', 'archive_libraries', 'archive_library', 'archive_file', 'archive_record', 'archive_redeem',
  ]) assert.ok(names.includes(required), `MCP tool is missing: ${required}`)
  log('MCP bridge negotiates and exposes the archive tools')

  const visibleCollections = await tool('archive_collections')
  assert.ok(visibleCollections.some(item => item.name === 'DeepSeek Harness'))
  const visibleChats = await tool('archive_chats', { limit: 200 })
  assert.ok(visibleChats.some(item => item.id === chat.id), 'imported chat is not visible through MCP')
  const detail = await tool('archive_chat', { id: chat.id, limit: 200, eventLimit: 200 })
  assert.ok(detail.messages.length >= 4, 'chat messages are not visible through MCP')
  assert.ok(detail.events.length >= 2, 'technical events are not visible through MCP')
  log('MCP reads chats, messages and technical events')

  const searchWord = String(chat.title).split(/\s+/)[0]
  const found = await tool('archive_search', { query: searchWord, limit: 50 })
  assert.ok(found.length > 0, 'MCP search returned no results')
  log('MCP search returns the imported session')

  const projects = await tool('archive_projects')
  assert.ok(projects.some(item => item.id === project.id), 'granted project is not visible')
  const projectDetail = await tool('archive_project', { id: project.id, limit: 100 })
  assert.ok(projectDetail.items.some(item => item.entity === 'chat' && item.id === chat.id), 'project links are not visible')
  const libraries = await tool('archive_libraries')
  assert.ok(libraries.some(item => item.id === library.id), 'granted library is not visible')
  const libraryDetail = await tool('archive_library', { id: library.id, limit: 100 })
  assert.ok(libraryDetail.items.some(item => item.entity === 'memory' && item.id === memory.id), 'library links are not visible')
  log('MCP reads only granted projects and libraries')

  const memoryResults = await tool('archive_memory', { query: memoryMarker, literal: true, limit: 50 })
  assert.ok(memoryResults.some(item => item.id === memory.id && item.text.includes(memoryMarker)), 'memory is not visible')
  const record = await tool('archive_record', { id: memory.id, kind: 'memory', length: 1000, raw: false })
  assert.ok(record.text.includes(memoryMarker), 'memory fragment is not visible')
  log('MCP reads long-term memory with owner-enabled access')

  const image = detail.messages.flatMap(item => item.attachments ?? [])
    .find(item => String(item.mime).startsWith('image/'))
  assert.ok(image, 'the imported chat has no image attachment')
  const file = await rpc('tools/call', { name: 'archive_file', arguments: { id: image.id } })
  assert.equal(file.isError, false, 'archive_file failed')
  assert.equal(file.content?.[0]?.type, 'image', 'archive_file did not return image content')
  assert.ok((file.content?.[0]?.data?.length ?? 0) > 0, 'archive_file returned no image bytes')
  log('MCP reads a permitted image attachment')

  console.log(JSON.stringify({ ok: true, profile: profile.id, project: project.id, library: library.id, chat: chat.id }))
} finally {
  try { child.stdin.end() } catch {}
  exitCode = await Promise.race([exit, new Promise(resolve => setTimeout(() => resolve(null), 3000))])
  if (exitCode === null) child.kill()
  lines.close()
  if (stderr.trim().length > 0) console.error(stderr.trim().slice(-1000))
}
assert.equal(exitCode, 0, 'MCP bridge did not exit cleanly')
