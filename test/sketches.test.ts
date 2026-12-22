import { test } from 'node:test'
import type { TestContext } from 'node:test'
import assert from 'node:assert/strict'
import { existsSync } from 'node:fs'
import { mkdir, mkdtemp, readFile, rm, symlink, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { Client } from '@modelcontextprotocol/sdk/client/index.js'
import { InMemoryTransport } from '@modelcontextprotocol/sdk/inMemory.js'
import { newSketch, sketchModelId, splitSketchModelId } from '../src/core/sketches.ts'
import { emptyModel } from '../src/core/model.ts'
import type { Model } from '../src/core/model.ts'
import type { State } from '../src/core/state.ts'
import { hasSketch, listSketches, modelOfSketch, repoOf, sketchDir } from '../src/node/sketches.ts'
import { createSketch, deleteSketch } from '../src/node/sketchwrites.ts'
import { loadDir, loadReport, loadState } from '../src/node/files.ts'
import { createMcpServer } from '../src/node/mcp.ts'
import { startServer } from '../src/node/server.ts'

type Loaded = Extract<State, { model: unknown }>

/** A home network: a house with a router and a laptop in it, a printer outside, and lines between them. */
const home = (): Model => ({
  ...emptyModel(),
  meta: { name: 'Home', lines: 'curved', icons: { plug: 'M4 4h16' } },
  objects: {
    house: { type: 'system', name: 'House' },
    router: { type: 'app', name: 'Router', in: 'house', icon: 'plug' },
    laptop: { type: 'app', name: 'Laptop', in: 'house' },
    printer: { type: 'system', name: 'Printer' },
  },
  connections: [{ from: 'laptop', to: 'router', label: 'sends packets' }, { from: 'router', to: 'printer' }],
})

/** A repo with flowy/ holding the home network, and nothing else. */
async function repo(t: TestContext) {
  const root = await mkdtemp(join(tmpdir(), 'flowy-sketches-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const dir = join(root, 'flowy')
  await mkdir(dir)
  await writeFile(join(dir, 'model.yaml'), 'name: Home\nobjects:\n  house:\n    type: system\n    name: House\n  router:\n    type: app\n    name: Router\n    in: house\n')
  return { root, dir }
}

test('a new sketch copies the shapes it names, what they sit in and the lines between them', () => {
  const sketch = newSketch(home(), { name: 'LAN', about: 'Packets on the LAN.', copy: ['router', 'laptop'] })
  assert.deepEqual(Object.keys(sketch.objects), ['house', 'router', 'laptop'])
  assert.deepEqual(sketch.connections, [{ from: 'laptop', to: 'router', label: 'sends packets' }])
  assert.deepEqual(sketch.meta, { name: 'LAN', about: 'Packets on the LAN.', pairs: 'separate', icons: { plug: 'M4 4h16' }, lines: 'curved' })
  assert.deepEqual(sketch.flows, {})
})

test('a copy is a copy: changing it leaves the model as it was', () => {
  const model = home()
  const sketch = newSketch(model, { name: 'LAN', copy: ['router'] })
  sketch.objects.router.name = 'Mesh'
  assert.equal(model.objects.router.name, 'Router')
})

test('a new sketch with nothing to copy is empty, and one naming a shape that is not there is refused', () => {
  assert.deepEqual(newSketch(home(), { name: 'Blank' }).objects, {})
  assert.throws(() => newSketch(home(), { name: 'X', copy: ['router', 'fridge'] }), /no shape "fridge"/)
})

test('a sketch id names its model and its sketch', () => {
  assert.equal(sketchModelId('', 'lan'), 'sketches/lan')
  assert.equal(sketchModelId('flowy', 'lan'), 'flowy/sketches/lan')
  assert.deepEqual(splitSketchModelId('flowy/sketches/lan'), { model: 'flowy', id: 'lan' })
  assert.deepEqual(splitSketchModelId('sketches/lan'), { model: '', id: 'lan' })
  assert.equal(splitSketchModelId('flowy'), undefined)
  assert.equal(splitSketchModelId('flowy/sketches/Bad Name'), undefined)
})

test('the model never reads its sketches, and its state lists them', async t => {
  const { root, dir } = await repo(t)
  await mkdir(join(dir, 'sketches', 'lan', 'flows'), { recursive: true })
  await writeFile(join(dir, 'sketches', 'lan', 'model.yaml'), 'name: LAN transfer\nobjects:\n  nas:\n    type: system\n    name: NAS\n')
  await writeFile(join(dir, 'sketches', 'lan', 'flows', 'copy.yaml'), 'name: Copy\nview: root\nsteps:\n  - from: nas\n    text: Stores\n')
  await mkdir(join(dir, 'sketches', 'empty-folder'))
  const { model } = await loadDir(dir)
  assert.deepEqual(Object.keys(model.objects), ['house', 'router'])
  assert.deepEqual(model.flows, {})
  assert.deepEqual(await listSketches(dir), [{ id: 'lan', name: 'LAN transfer' }])
  const state = (await loadState(dir)) as Loaded
  assert.deepEqual(state.sketches, [{ id: 'lan', name: 'LAN transfer' }])
  assert.equal(state.sketch, undefined)
  const sketch = (await loadState(join(dir, 'sketches', 'lan'))) as Loaded
  assert.deepEqual(sketch.sketch, { of: 'Home' })
  assert.equal(sketch.sketches, undefined)
  assert.deepEqual(Object.keys(sketch.flows), ['copy'])
  assert.equal(modelOfSketch(join(dir, 'sketches', 'lan')), dir)
  assert.equal(modelOfSketch(dir), undefined)
  assert.equal(repoOf(join(dir, 'sketches', 'lan')), root) // a copied shape's code paths still start at the repo
})

test('a sketch\'s code paths are read from the repo, as the model\'s are', async t => {
  const { root, dir } = await repo(t)
  await mkdir(join(root, 'src'))
  await mkdir(join(dir, 'sketches', 'lan'), { recursive: true })
  await writeFile(join(dir, 'sketches', 'lan', 'model.yaml'), 'objects:\n  nas:\n    type: system\n    name: NAS\n    code: [src/]\n')
  const { problems } = await loadReport(join(dir, 'sketches', 'lan'))
  assert.deepEqual(problems.filter(p => /code|src/.test(p.message)), [])
})

test('the server opens a sketch by its id and makes a new one', async t => {
  const { root, dir } = await repo(t)
  const server = await startServer({ dir, ui: join(root, 'ui'), port: 0 })
  t.after(() => server.close())
  const base = `http://127.0.0.1:${server.port}`
  assert.equal((await fetch(`${base}/api/state?model=sketches%2Flan`)).status, 404) // not there yet
  const make = (body: unknown, headers: Record<string, string> = { 'X-Flowy': '1' }) => fetch(`${base}/api/sketches`, { method: 'POST', headers, body: JSON.stringify(body) })
  assert.equal((await make({ id: 'lan', name: 'LAN' }, {})).status, 403)
  assert.equal((await make({ id: 'Bad id', name: 'LAN' })).status, 400)
  assert.equal((await make({ id: 'lan', name: ' ' })).status, 400)
  const made = await make({ id: 'lan', name: 'LAN transfer' })
  assert.equal(made.status, 201)
  assert.deepEqual(await made.json(), { id: 'sketches/lan' })
  assert.equal((await make({ id: 'lan', name: 'Again' })).status, 409)
  const sketch = (await (await fetch(`${base}/api/state?model=sketches%2Flan`)).json()) as Loaded
  assert.equal(sketch.model.meta.name, 'LAN transfer')
  assert.deepEqual(sketch.sketch, { of: 'Home' })
  // A write to the sketch lands in its folder and leaves the model alone.
  const res = await fetch(`${base}/api/file/model.yaml?model=sketches%2Flan`, {
    method: 'PUT', headers: { 'X-Flowy': '1' },
    body: JSON.stringify({ version: sketch.versions['model.yaml'], data: { name: 'LAN transfer', objects: { nas: { type: 'system', name: 'NAS' } }, connections: [] } }),
  })
  assert.equal(res.status, 200)
  assert.match(await readFile(join(dir, 'sketches', 'lan', 'model.yaml'), 'utf8'), /NAS/)
  assert.doesNotMatch(await readFile(join(dir, 'model.yaml'), 'utf8'), /NAS/)
  const model = (await (await fetch(`${base}/api/state`)).json()) as Loaded
  assert.deepEqual(model.sketches, [{ id: 'lan', name: 'LAN transfer' }])
  // A sketch holds no sketches.
  const inner = await fetch(`${base}/api/sketches?model=sketches%2Flan`, { method: 'POST', headers: { 'X-Flowy': '1' }, body: JSON.stringify({ id: 'x', name: 'X' }) })
  assert.equal(inner.status, 400)
})

/** An MCP client on the home network's folder. */
async function mcp(t: TestContext) {
  const { dir } = await repo(t)
  const [serverSide, clientSide] = InMemoryTransport.createLinkedPair()
  await createMcpServer(dir).connect(serverSide)
  const client = new Client({ name: 'test', version: '0.0.0' })
  await client.connect(clientSide)
  t.after(() => client.close())
  const call = async (name: string, args: Record<string, unknown> = {}) => {
    const result = await client.callTool({ name, arguments: args })
    return { error: result.isError === true, text: (result.content as { text: string }[])[0].text }
  }
  return { dir, call }
}

test('mcp: an AI sketches a flow between real shapes without touching the model', async t => {
  const { dir, call } = await mcp(t)
  const made = await call('new_sketch', { id: 'wlan', name: 'WLAN transfer', copy: ['router'] })
  assert.equal(made.error, false, made.text)
  assert.match(made.text, /2 shapes and 0 lines/)
  assert.equal((await call('put_object', { sketch: 'wlan', id: 'phone', type: 'app', in: 'house', name: 'Phone' })).error, false)
  assert.equal((await call('connect', { sketch: 'wlan', from: 'phone', to: 'router', label: 'sends over Wi-Fi' })).error, false)
  const flow = await call('put_flow', { sketch: 'wlan', id: 'send', name: 'Send a photo', view: 'house', steps: [{ from: 'phone', to: 'router', text: 'Sends the photo' }] })
  assert.equal(flow.error, false, flow.text)
  const sketch = JSON.parse((await call('get_model', { sketch: 'wlan' })).text)
  assert.deepEqual(Object.keys(sketch.objects).sort(), ['house', 'phone', 'router'])
  const model = JSON.parse((await call('get_model')).text)
  assert.deepEqual(Object.keys(model.objects).sort(), ['house', 'router'])
  assert.deepEqual(Object.keys(model.flows), [])
  assert.ok(existsSync(join(dir, 'sketches', 'wlan', 'flows', 'send.yaml')))
  assert.deepEqual(JSON.parse((await call('get_sketches')).text), { sketches: [{ id: 'wlan', name: 'WLAN transfer' }] })
})

test('mcp: a sketch that is not there is refused, and delete_sketch removes one', async t => {
  const { dir, call } = await mcp(t)
  const missing = await call('get_model', { sketch: 'nope' })
  assert.equal(missing.error, true)
  assert.match(missing.text, /no sketch "nope"/)
  assert.equal((await call('new_sketch', { id: 'lan', name: 'LAN', copy: ['fridge'] })).error, true)
  assert.equal(existsSync(join(dir, 'sketches', 'lan')), false) // nothing half made
  assert.equal((await call('new_sketch', { id: 'lan', name: 'LAN' })).error, false)
  assert.equal((await call('new_sketch', { id: 'lan', name: 'LAN' })).error, true)
  assert.equal((await call('delete_sketch', { id: 'lan' })).error, false)
  assert.equal(existsSync(join(dir, 'sketches', 'lan')), false)
  assert.equal((await call('delete_sketch', { id: 'lan' })).error, true)
})

test('a sketches/ link pointing outside the model folder cannot read, create or delete sketches outside', async t => {
  const { root, dir } = await repo(t)
  const outside = join(root, 'outside')
  await mkdir(join(outside, 'secret'), { recursive: true })
  await writeFile(join(outside, 'secret', 'model.yaml'), 'name: Secret\nobjects: {}\nconnections: []\n')
  try {
    await symlink(outside, join(dir, 'sketches'), 'junction')
  } catch {
    t.skip('cannot create directory symlink/junction in this environment')
    return
  }
  assert.equal(hasSketch(dir, 'secret'), false)
  assert.deepEqual(await listSketches(dir), [])
  await assert.rejects(createSketch(dir, 'escape', newSketch(emptyModel(), { name: 'Escape' })), /points outside the folder/)
  assert.equal(existsSync(join(outside, 'escape')), false)
  await assert.rejects(deleteSketch(dir, 'secret'), /no sketch "secret"/)
  assert.ok(existsSync(join(outside, 'secret', 'model.yaml')))
})

test('the server stops serving a sketch after it is deleted on disk and refuses to recreate it', async t => {
  const { root, dir } = await repo(t)
  await createSketch(dir, 'temp', newSketch(emptyModel(), { name: 'Temp' }))
  const server = await startServer({ dir, ui: join(root, 'ui'), port: 0 })
  t.after(() => server.close())
  const base = `http://127.0.0.1:${server.port}`
  const before = await fetch(`${base}/api/state?model=sketches%2Ftemp`)
  assert.equal(before.status, 200)
  const loaded = (await before.json()) as Loaded
  await deleteSketch(dir, 'temp')
  const after = await fetch(`${base}/api/state?model=sketches%2Ftemp`)
  assert.equal(after.status, 404)
  const put = await fetch(`${base}/api/file/model.yaml?model=sketches%2Ftemp`, {
    method: 'PUT', headers: { 'X-Flowy': '1' },
    body: JSON.stringify({ version: loaded.versions['model.yaml'], data: { name: 'Back', objects: {}, connections: [] } }),
  })
  assert.equal(put.status, 404)
  assert.equal(existsSync(join(dir, 'sketches', 'temp')), false)
})
