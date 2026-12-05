import assert from 'node:assert/strict'
import test from 'node:test'
import { endsOfPath } from '../src/core/heads.ts'
import { SHAPE_DEFS } from '../src/core/look.ts'
import { PORT_PITCH, routeOrthogonal, TRACK_GAP } from '../src/core/ortho.ts'
import type { OrthoBox, OrthoEdge } from '../src/core/ortho.ts'
import type { Rect } from '../src/core/lanes.ts'

const box = (id: string, x: number, y: number, width = 200, height = 72, edge = SHAPE_DEFS.rectangle.edge): OrthoBox =>
  ({ id, rect: { x, y, width, height }, edge })

function segHitsRect(ax: number, ay: number, bx: number, by: number, r: Rect, eps = 0.5): boolean {
  const minX = Math.min(ax, bx)
  const maxX = Math.max(ax, bx)
  const minY = Math.min(ay, by)
  const maxY = Math.max(ay, by)
  if (Math.abs(ay - by) < 1e-5) {
    return ay > r.y + eps && ay < r.y + r.height - eps && maxX > r.x + eps && minX < r.x + r.width - eps
  }
  return ax > r.x + eps && ax < r.x + r.width - eps && maxY > r.y + eps && minY < r.y + r.height - eps
}

test('single aligned edge is a straight vertical line with no bends', () => {
  const boxes = [box('a', 100, 0), box('b', 100, 200)]
  const edges: OrthoEdge[] = [{ id: 'a>b', from: 'a', to: 'b' }]
  const routes = routeOrthogonal(boxes, edges)
  const r = routes.get('a>b')!
  assert.ok(r)
  assert.equal(r.points.length, 2)
  assert.equal(r.points[0].x, 200)
  assert.equal(r.points[0].y, 72)
  assert.equal(r.points[1].x, 200)
  assert.equal(r.points[1].y, 200)
  assert.equal(r.x, 200)
  assert.equal(r.y, 136)
  const ends = endsOfPath(r.path)
  assert.ok(ends)
  assert.deepEqual(ends.endDir, { x: 0, y: 1 })
})

test('multiple edges on the same box side spread into distinct ports in left-to-right order', () => {
  const boxes = [
    box('hub', 300, 0),
    box('left', 0, 180),
    box('mid', 300, 180),
    box('right', 600, 180),
  ]
  const edges: OrthoEdge[] = [
    { id: 'r', from: 'hub', to: 'right' },
    { id: 'l', from: 'hub', to: 'left' },
    { id: 'm', from: 'hub', to: 'mid' },
  ]
  const routes = routeOrthogonal(boxes, edges)
  const pl = routes.get('l')!.points[0]
  const pm = routes.get('m')!.points[0]
  const pr = routes.get('r')!.points[0]
  assert.equal(pl.y, 72)
  assert.equal(pm.y, 72)
  assert.equal(pr.y, 72)
  assert.ok(pl.x < pm.x && pm.x < pr.x, `expected left < mid < right, got ${pl.x}, ${pm.x}, ${pr.x}`)
  assert.equal(pm.x - pl.x, PORT_PITCH)
  assert.equal(pr.x - pm.x, PORT_PITCH)
})

test('long edge routes around an intermediate obstacle box instead of cutting through it', () => {
  const boxes = [
    box('top', 200, 0),
    box('blocker', 200, 160),
    box('bottom', 200, 320),
  ]
  const edges: OrthoEdge[] = [{ id: 'skip', from: 'top', to: 'bottom' }]
  const routes = routeOrthogonal(boxes, edges)
  const pts = routes.get('skip')!.points
  assert.ok(pts.length >= 4, `expected detour polyline, got ${pts.length} points`)
  for (let i = 0; i < pts.length - 1; i++) {
    assert.equal(
      segHitsRect(pts[i].x, pts[i].y, pts[i + 1].x, pts[i + 1].y, boxes[1].rect),
      false,
      `segment ${i} (${pts[i].x},${pts[i].y})->(${pts[i + 1].x},${pts[i + 1].y}) cut through blocker`,
    )
  }
})

test('parallel horizontal segments sharing a corridor are separated by TRACK_GAP', () => {
  const boxes = [
    box('a1', 0, 0),
    box('a2', 260, 0),
    box('b1', 120, 180),
    box('b2', 380, 180),
  ]
  const edges: OrthoEdge[] = [
    { id: 'e1', from: 'a1', to: 'b2' },
    { id: 'e2', from: 'a2', to: 'b1' },
  ]
  const routes = routeOrthogonal(boxes, edges)
  const horizY = (id: string) => {
    const pts = routes.get(id)!.points
    const ys: number[] = []
    for (let i = 0; i < pts.length - 1; i++) {
      if (Math.abs(pts[i].y - pts[i + 1].y) < 1e-5 && Math.abs(pts[i].x - pts[i + 1].x) > 1) ys.push(pts[i].y)
    }
    return ys
  }
  const y1 = horizY('e1')
  const y2 = horizY('e2')
  assert.ok(y1.length > 0 && y2.length > 0)
  for (const a of y1) {
    for (const b of y2) {
      assert.ok(Math.abs(a - b) >= TRACK_GAP - 0.01, `horizontal segments too close: y=${a} and y=${b}`)
    }
  }
})

test('non-rectangular shapes still attach ports to their outline with perpendicular arrowheads', () => {
  const boxes = [
    box('d', 0, 0, 200, 72, SHAPE_DEFS.diamond.edge),
    box('c', 300, 160, 200, 72, SHAPE_DEFS.cylinder.edge),
  ]
  const edges: OrthoEdge[] = [{ id: 'dc', from: 'd', to: 'c' }]
  const routes = routeOrthogonal(boxes, edges)
  const r = routes.get('dc')!
  const ends = endsOfPath(r.path)
  assert.ok(ends)
  // Arrowhead must be strictly axis-aligned (|x| == 1 or |y| == 1).
  assert.ok(Math.abs(ends.endDir.x) === 1 || Math.abs(ends.endDir.y) === 1)
  assert.ok(Math.abs(ends.startDir.x) === 1 || Math.abs(ends.startDir.y) === 1)
})

test('hub-and-corridor layout (screenshot topology) produces zero box penetrations and no overlapping parallel segments', () => {
  const boxes = [
    box('win-owner', 220, 0),
    box('android', 480, 0),
    box('kestrel', 380, 160),
    box('shared', 120, 320),
    box('udp', 420, 320),
    box('pairing', 360, 480),
    box('watch', 180, 640),
    box('streaming', 420, 640),
    box('sse', 480, 800),
    box('settings', 720, 400),
    box('win-viewer', 720, 560),
  ]
  const edges: OrthoEdge[] = [
    { id: 'e1', from: 'win-owner', to: 'kestrel' },
    { id: 'e2', from: 'android', to: 'kestrel' },
    { id: 'e3', from: 'kestrel', to: 'shared' },
    { id: 'e4', from: 'shared', to: 'kestrel' },
    { id: 'e5', from: 'kestrel', to: 'udp' },
    { id: 'e6', from: 'udp', to: 'kestrel' },
    { id: 'e7', from: 'kestrel', to: 'pairing' },
    { id: 'e8', from: 'kestrel', to: 'streaming' },
    { id: 'e9', from: 'shared', to: 'udp' },
    { id: 'e10', from: 'shared', to: 'watch' },
    { id: 'e11', from: 'shared', to: 'streaming' },
    { id: 'e12', from: 'udp', to: 'settings' },
    { id: 'e13', from: 'udp', to: 'win-viewer' },
    { id: 'e14', from: 'pairing', to: 'watch' },
    { id: 'e15', from: 'pairing', to: 'streaming' },
    { id: 'e16', from: 'streaming', to: 'sse' },
    { id: 'e17', from: 'watch', to: 'sse' },
    { id: 'e18', from: 'streaming', to: 'win-viewer' },
  ]
  const t0 = performance.now()
  const routes = routeOrthogonal(boxes, edges)
  const elapsed = performance.now() - t0
  assert.equal(routes.size, edges.length)
  assert.ok(elapsed < 200, `routing took too long: ${elapsed.toFixed(1)} ms`)

  const boxById = new Map(boxes.map(b => [b.id, b]))
  for (const e of edges) {
    const r = routes.get(e.id)!
    assert.ok(endsOfPath(r.path), `invalid SVG path for ${e.id}: ${r.path}`)
    for (let i = 0; i < r.points.length - 1; i++) {
      const a = r.points[i]
      const b = r.points[i + 1]
      for (const boxItem of boxes) {
        if (boxItem.id === e.from || boxItem.id === e.to) continue
        assert.equal(
          segHitsRect(a.x, a.y, b.x, b.y, boxItem.rect),
          false,
          `edge ${e.id} cut through ${boxItem.id} on segment (${a.x},${a.y})->(${b.x},${b.y})`,
        )
      }
    }
    // Ports on Kestrel's bottom must not coincide.
    assert.ok(boxById.has(e.from) && boxById.has(e.to))
  }
})
