import type { Point } from './heads.ts'
import { leaveAt, round3 } from './lanes.ts'
import type { Outline, PortSide, Rect } from './lanes.ts'

/**
 * Graph-wide orthogonal (right-angled) edge router for a view's lone lines.
 *
 * Unlike independent per-edge smooth-step paths — which pile every connection on a box side onto the
 * same midpoint port, run parallel segments a couple of pixels apart and cut straight through other
 * boxes — this routes the view as a whole in four passes:
 *   1. Pick facing sides and spread multiple ports along each side in crossing-free angular order.
 *   2. Build an orthogonal visibility/corridor grid around all boxes and run deterministic A* per edge
 *      with penalties for bends, box interiors, crossings and shared grid segments.
 *   3. Separate parallel interior segments that share a corridor onto evenly spaced tracks, ordered
 *      to minimise crossings between their vertical/horizontal legs.
 *   4. Round each 90-degree corner and place the label anchor at the midpoint of the longest segment.
 *
 * Uses `+ - * /`, `Math.sqrt`, `Math.abs`, `Math.min`, `Math.max` and `round3` only (no trig,
 * `hypot` or `pow`), with deterministic tie-breaking, so the C# twin in desktop/Flowy.Core/OrthoRoute.cs
 * produces identical paths.
 */

/** A box on the canvas for orthogonal routing: its id, rectangle, and optional non-rectangular outline. */
export type OrthoBox = { readonly id: string; readonly rect: Rect; readonly edge?: Outline }

/** A directed edge to route between two boxes. */
export type OrthoEdge = { readonly id: string; readonly from: string; readonly to: string }

/** A routed orthogonal edge: SVG path (`M`/`L`/`Q`), label anchor `(x, y)` and simplified vertices. */
export type OrthoPath = { readonly path: string; readonly x: number; readonly y: number; readonly points: readonly Point[] }

/** Spacing between adjacent ports on the same side of a box. */
export const PORT_PITCH = 16
/** Minimum inset from a box corner to the outermost port on that side. */
export const PORT_MARGIN = 14
/** Clearance around every box when placing corridor grid lines. */
export const BOX_PAD = 16
/** Preferred straight stub length leaving/entering a port before the first turn. */
export const STUB = 16
/** Minimum spacing between parallel interior segments in the same corridor. */
export const TRACK_GAP = 10
/** Minimum clearance between a shifted interior track and a nearby box border. */
export const BOX_CLEARANCE = 10
/** Corner radius for 90-degree turns (matches smooth-step). */
export const CORNER_RADIUS = 8

const HIT_PAD = 4
const MIN_STUB = 6
const BEND_PENALTY = 40
const CROSS_PENALTY = 35
const OVERLAP_PENALTY = 18
const BOX_PENALTY = 10000
const MAX_EXTRA_LINES = 80

const OUT: Record<PortSide, readonly [number, number]> = {
  top: [0, -1],
  bottom: [0, 1],
  left: [-1, 0],
  right: [1, 0],
}

/** Directions: 0 = right (+x), 1 = left (-x), 2 = down (+y), 3 = up (-y). */
const DIR_DX = [1, -1, 0, 0] as const
const DIR_DY = [0, 0, 1, -1] as const
const OPPOSITE_DIR = [1, 0, 3, 2] as const

const sideToDir = (side: PortSide): number => (side === 'right' ? 0 : side === 'left' ? 1 : side === 'bottom' ? 2 : 3)
const centreOf = (r: Rect): Point => ({ x: r.x + r.width / 2, y: r.y + r.height / 2 })
const sign = (x: number): number => (x > 0 ? 1 : x < 0 ? -1 : 0)
const pt = (x: number, y: number): Point => ({ x: round3(x), y: round3(y) })

function facing(from: Rect, to: Rect): PortSide {
  const dx = to.x + to.width / 2 - (from.x + from.width / 2)
  const dy = to.y + to.height / 2 - (from.y + from.height / 2)
  if (Math.abs(dx) * from.height > Math.abs(dy) * from.width) return dx > 0 ? 'right' : 'left'
  return dy > 0 ? 'bottom' : 'top'
}

type Endpoint = {
  edgeIdx: number
  isFrom: boolean
  box: OrthoBox
  other: OrthoBox
  side: PortSide
}

type EdgeSpec = {
  idx: number
  edge: OrthoEdge
  fromBox: OrthoBox
  toBox: OrthoBox
  fromSide: PortSide
  toSide: PortSide
  fromPort: Point
  toPort: Point
  fromStub: Point
  toStub: Point
}

/** Stage 1: assign sides and spread multiple ports on each (box, side) in crossing-free order. */
function assignPorts(boxMap: Map<string, OrthoBox>, edges: readonly OrthoEdge[]): EdgeSpec[] {
  const specs: EdgeSpec[] = []
  const groups = new Map<string, Endpoint[]>()

  for (let i = 0; i < edges.length; i++) {
    const e = edges[i]
    if (e.from === e.to) continue
    const fromBox = boxMap.get(e.from)
    const toBox = boxMap.get(e.to)
    if (!fromBox || !toBox) continue
    const fromSide = facing(fromBox.rect, toBox.rect)
    const toSide = facing(toBox.rect, fromBox.rect)
    const idx = specs.length
    const zero = { x: 0, y: 0 }
    specs.push({ idx, edge: e, fromBox, toBox, fromSide, toSide, fromPort: zero, toPort: zero, fromStub: zero, toStub: zero })

    const add = (box: OrthoBox, other: OrthoBox, side: PortSide, isFrom: boolean) => {
      const key = `${box.id}\u0001${side}`
      let list = groups.get(key)
      if (!list) {
        list = []
        groups.set(key, list)
      }
      list.push({ edgeIdx: idx, isFrom, box, other, side })
    }
    add(fromBox, toBox, fromSide, true)
    add(toBox, fromBox, toSide, false)
  }

  for (const list of groups.values()) {
    const side = list[0].side
    const horizSide = side === 'top' || side === 'bottom'
    const rect = list[0].box.rect
    const edge = list[0].box.edge ?? []
    const sc = centreOf(rect)
    const [outX, outY] = OUT[side]

    if (list.length > 1) {
      list.sort((a, b) => {
        const oa = centreOf(a.other.rect)
        const ob = centreOf(b.other.rect)
        const dxa = oa.x - sc.x
        const dya = oa.y - sc.y
        const dxb = ob.x - sc.x
        const dyb = ob.y - sc.y
        const keyA = horizSide ? dxa / Math.max(Math.abs(dya), 1) : dya / Math.max(Math.abs(dxa), 1)
        const keyB = horizSide ? dxb / Math.max(Math.abs(dyb), 1) : dyb / Math.max(Math.abs(dxb), 1)
        if (Math.abs(keyA - keyB) > 1e-9) return keyA < keyB ? -1 : 1
        if (horizSide) {
          if (oa.x !== ob.x) return oa.x < ob.x ? -1 : 1
          if (oa.y !== ob.y) return oa.y < ob.y ? -1 : 1
        } else {
          if (oa.y !== ob.y) return oa.y < ob.y ? -1 : 1
          if (oa.x !== ob.x) return oa.x < ob.x ? -1 : 1
        }
        return a.edgeIdx - b.edgeIdx
      })
    }

    const sideLen = horizSide ? rect.width : rect.height
    const usable = Math.max(0, sideLen - 2 * PORT_MARGIN)
    const pitch = list.length > 1 ? Math.min(PORT_PITCH, usable / (list.length - 1)) : 0

    for (let i = 0; i < list.length; i++) {
      const ep = list[i]
      const offset = (i - (list.length - 1) / 2) * pitch
      const shifted = horizSide ? { x: sc.x + offset, y: sc.y } : { x: sc.x, y: sc.y + offset }
      const p = leaveAt(rect, edge, outX, outY, shifted)
      const rounded = pt(p.x, p.y)
      if (ep.isFrom) specs[ep.edgeIdx].fromPort = rounded
      else specs[ep.edgeIdx].toPort = rounded
    }
  }

  for (const s of specs) {
    const [fx, fy] = OUT[s.fromSide]
    const [tx, ty] = OUT[s.toSide]
    const opposite = fx + tx === 0 && fy + ty === 0
    let stubLen = STUB
    if (opposite) {
      const gap = (s.toPort.x - s.fromPort.x) * fx + (s.toPort.y - s.fromPort.y) * fy
      if (gap > 0 && gap < 2 * STUB) stubLen = Math.max(MIN_STUB, gap / 2)
    }
    s.fromStub = pt(s.fromPort.x + fx * stubLen, s.fromPort.y + fy * stubLen)
    s.toStub = pt(s.toPort.x + tx * stubLen, s.toPort.y + ty * stubLen)
  }

  return specs
}

/** Deduplicate sorted coordinates, always preserving required port/stub coordinates. */
function buildAxis(required: readonly number[], optional: readonly number[]): number[] {
  const reqSorted = [...required].map(round3).sort((a, b) => a - b)
  const reqUnique: number[] = []
  for (const v of reqSorted) {
    if (reqUnique.length === 0 || Math.abs(v - reqUnique[reqUnique.length - 1]) > 1e-6) reqUnique.push(v)
  }
  const optSorted = [...optional].map(round3).sort((a, b) => a - b)
  const extras: number[] = []
  const minGap = optSorted.length > MAX_EXTRA_LINES ? 6 : 2
  for (const v of optSorted) {
    let near = false
    for (const r of reqUnique) {
      if (Math.abs(v - r) < 1) {
        near = true
        break
      }
    }
    if (near) continue
    if (extras.length > 0 && Math.abs(v - extras[extras.length - 1]) < minGap) continue
    extras.push(v)
  }
  return [...reqUnique, ...extras].sort((a, b) => a - b)
}

function indexOfCoord(axis: readonly number[], value: number): number {
  let lo = 0
  let hi = axis.length - 1
  while (lo <= hi) {
    const mid = (lo + hi) >> 1
    if (Math.abs(axis[mid] - value) < 1e-5) return mid
    if (axis[mid] < value) lo = mid + 1
    else hi = mid - 1
  }
  // Fallback to nearest
  let best = 0
  let bestDist = Infinity
  for (let i = 0; i < axis.length; i++) {
    const d = Math.abs(axis[i] - value)
    if (d < bestDist) {
      bestDist = d
      best = i
    }
  }
  return best
}

type HeapItem = { f: number; h: number; state: number }

class MinHeap {
  private readonly items: HeapItem[] = []

  get size(): number {
    return this.items.length
  }

  push(item: HeapItem): void {
    const a = this.items
    a.push(item)
    let i = a.length - 1
    while (i > 0) {
      const p = (i - 1) >> 1
      if (this.less(a[i], a[p])) {
        const tmp = a[i]
        a[i] = a[p]
        a[p] = tmp
        i = p
      } else break
    }
  }

  pop(): HeapItem {
    const a = this.items
    const top = a[0]
    const last = a.pop()!
    if (a.length > 0) {
      a[0] = last
      let i = 0
      const n = a.length
      while (true) {
        const l = (i << 1) + 1
        const r = l + 1
        let smallest = i
        if (l < n && this.less(a[l], a[smallest])) smallest = l
        if (r < n && this.less(a[r], a[smallest])) smallest = r
        if (smallest === i) break
        const tmp = a[i]
        a[i] = a[smallest]
        a[smallest] = tmp
        i = smallest
      }
    }
    return top
  }

  private less(a: HeapItem, b: HeapItem): boolean {
    if (Math.abs(a.f - b.f) > 1e-9) return a.f < b.f
    if (Math.abs(a.h - b.h) > 1e-9) return a.h < b.h
    return a.state < b.state
  }
}

/** Collapse consecutive duplicate or collinear vertices. */
function simplify(raw: readonly Point[]): Point[] {
  const out: Point[] = []
  for (const p of raw) {
    if (out.length > 0 && Math.abs(out[out.length - 1].x - p.x) < 1e-5 && Math.abs(out[out.length - 1].y - p.y) < 1e-5) continue
    out.push(p)
  }
  if (out.length <= 2) return out
  const clean: Point[] = [out[0]]
  for (let i = 1; i < out.length - 1; i++) {
    const a = clean[clean.length - 1]
    const b = out[i]
    const c = out[i + 1]
    const sameX = Math.abs(a.x - b.x) < 1e-5 && Math.abs(b.x - c.x) < 1e-5
    const sameY = Math.abs(a.y - b.y) < 1e-5 && Math.abs(b.y - c.y) < 1e-5
    if (sameX || sameY) continue
    clean.push(b)
  }
  clean.push(out[out.length - 1])
  return clean
}

/** Stage 2: build visibility/corridor grid and route each edge with deterministic A*. */
function routeOnGrid(boxes: readonly OrthoBox[], specs: readonly EdgeSpec[]): Point[][] {
  const reqX: number[] = []
  const reqY: number[] = []
  const optX: number[] = []
  const optY: number[] = []

  let minX = Infinity
  let maxX = -Infinity
  let minY = Infinity
  let maxY = -Infinity
  const boxXs: number[] = []
  const boxYs: number[] = []

  for (const b of boxes) {
    const r = b.rect
    minX = Math.min(minX, r.x)
    maxX = Math.max(maxX, r.x + r.width)
    minY = Math.min(minY, r.y)
    maxY = Math.max(maxY, r.y + r.height)
    optX.push(r.x - BOX_PAD, r.x + r.width + BOX_PAD)
    optY.push(r.y - BOX_PAD, r.y + r.height + BOX_PAD)
    boxXs.push(r.x, r.x + r.width)
    boxYs.push(r.y, r.y + r.height)
  }

  // Corridor midpoints between consecutive box borders.
  boxXs.sort((a, b) => a - b)
  for (let i = 0; i + 1 < boxXs.length; i++) {
    if (boxXs[i + 1] - boxXs[i] >= 4) optX.push((boxXs[i] + boxXs[i + 1]) / 2)
  }
  boxYs.sort((a, b) => a - b)
  for (let i = 0; i + 1 < boxYs.length; i++) {
    if (boxYs[i + 1] - boxYs[i] >= 4) optY.push((boxYs[i] + boxYs[i + 1]) / 2)
  }

  if (boxes.length > 0) {
    optX.push(minX - 2 * BOX_PAD, maxX + 2 * BOX_PAD)
    optY.push(minY - 2 * BOX_PAD, maxY + 2 * BOX_PAD)
  }

  for (const s of specs) {
    reqX.push(s.fromPort.x, s.toPort.x, s.fromStub.x, s.toStub.x)
    reqY.push(s.fromPort.y, s.toPort.y, s.fromStub.y, s.toStub.y)
  }

  const xs = buildAxis(reqX, optX)
  const ys = buildAxis(reqY, optY)
  const W = xs.length
  const H = ys.length

  // Precompute which boxes each horizontal/vertical grid segment hits.
  // hHit[iy * W + ix] holds the count of boxes hit by (ix, iy) -> (ix + 1, iy), and we also store box indices for exact exemption.
  const hBoxes: number[][] = Array.from({ length: H * W }, () => [])
  const vBoxes: number[][] = Array.from({ length: H * W }, () => [])

  for (let bi = 0; bi < boxes.length; bi++) {
    const r = boxes[bi].rect
    for (let iy = 0; iy < H; iy++) {
      const y = ys[iy]
      if (y <= r.y - HIT_PAD || y >= r.y + r.height + HIT_PAD) continue
      for (let ix = 0; ix < W - 1; ix++) {
        if (xs[ix + 1] > r.x - HIT_PAD && xs[ix] < r.x + r.width + HIT_PAD) hBoxes[iy * W + ix].push(bi)
      }
    }
    for (let ix = 0; ix < W; ix++) {
      const x = xs[ix]
      if (x <= r.x - HIT_PAD || x >= r.x + r.width + HIT_PAD) continue
      for (let iy = 0; iy < H - 1; iy++) {
        if (ys[iy + 1] > r.y - HIT_PAD && ys[iy] < r.y + r.height + HIT_PAD) vBoxes[iy * W + ix].push(bi)
      }
    }
  }

  const boxIndex = new Map<string, number>()
  boxes.forEach((b, i) => boxIndex.set(b.id, i))

  // Track usage by already-routed edges for soft overlap/crossing avoidance.
  const hUsed = new Int32Array(H * W)
  const vUsed = new Int32Array(H * W)
  const hNodeUsed = new Int32Array(H * W)
  const vNodeUsed = new Int32Array(H * W)

  // Route shorter edges first so local connections take direct routes and long edges route around them.
  const order = specs.map((_, i) => i).sort((a, b) => {
    const sa = specs[a]
    const sb = specs[b]
    const da = Math.abs(sa.toPort.x - sa.fromPort.x) + Math.abs(sa.toPort.y - sa.fromPort.y)
    const db = Math.abs(sb.toPort.x - sb.fromPort.x) + Math.abs(sb.toPort.y - sb.fromPort.y)
    if (Math.abs(da - db) > 1e-6) return da < db ? -1 : 1
    return a - b
  })

  const totalStates = W * H * 4
  const dist = new Float64Array(totalStates)
  const prev = new Int32Array(totalStates)
  const closed = new Uint8Array(totalStates)

  const polylines: Point[][] = Array.from({ length: specs.length }, () => [])

  for (const si of order) {
    const s = specs[si]
    const sx = indexOfCoord(xs, s.fromPort.x)
    const sy = indexOfCoord(ys, s.fromPort.y)
    const tx = indexOfCoord(xs, s.toPort.x)
    const ty = indexOfCoord(ys, s.toPort.y)
    const startDir = sideToDir(s.fromSide)
    const targetArriveDir = OPPOSITE_DIR[sideToDir(s.toSide)]
    const fromBi = boxIndex.get(s.fromBox.id) ?? -1
    const toBi = boxIndex.get(s.toBox.id) ?? -1

    dist.fill(Infinity)
    prev.fill(-1)
    closed.fill(0)

    const heap = new MinHeap()
    const startState = (sy * W + sx) * 4 + startDir
    const h0 = Math.abs(xs[tx] - xs[sx]) + Math.abs(ys[ty] - ys[sy])
    dist[startState] = 0
    heap.push({ f: h0, h: h0, state: startState })

    let goalState = -1

    while (heap.size > 0) {
      const cur = heap.pop()
      const state = cur.state
      if (closed[state] !== 0) continue
      closed[state] = 1

      const dir = state & 3
      const cell = state >> 2
      const iy = Math.floor(cell / W)
      const ix = cell - iy * W

      if (ix === tx && iy === ty && dir === targetArriveDir) {
        goalState = state
        break
      }

      const gCur = dist[state]
      const atStart = ix === sx && iy === sy

      for (let nd = 0; nd < 4; nd++) {
        // Must leave source port in its outward direction; never reverse 180 degrees.
        if (atStart && nd !== startDir) continue
        if (!atStart && nd === OPPOSITE_DIR[dir]) continue

        const nx = ix + DIR_DX[nd]
        const ny = iy + DIR_DY[nd]
        if (nx < 0 || nx >= W || ny < 0 || ny >= H) continue

        const nState = (ny * W + nx) * 4 + nd
        if (closed[nState] !== 0) continue

        // If entering target port, must arrive from its outward side.
        if (nx === tx && ny === ty && nd !== targetArriveDir) continue

        const isHoriz = nd < 2
        const segIdx = isHoriz ? iy * W + Math.min(ix, nx) : Math.min(iy, ny) * W + ix
        const stepLen = isHoriz ? Math.abs(xs[nx] - xs[ix]) : Math.abs(ys[ny] - ys[iy])
        const hits = isHoriz ? hBoxes[segIdx] : vBoxes[segIdx]

        let boxCost = 0
        if (hits.length > 0) {
          const leavingFrom = atStart && nd === startDir
          const enteringTo = nx === tx && ny === ty && nd === targetArriveDir
          for (let hi = 0; hi < hits.length; hi++) {
            const bi = hits[hi]
            if (bi === fromBi && leavingFrom) continue
            if (bi === toBi && enteringTo) continue
            boxCost += BOX_PENALTY + stepLen * 10
          }
        }

        const bendCost = !atStart && nd !== dir ? BEND_PENALTY : 0
        const overlapCount = isHoriz ? hUsed[segIdx] : vUsed[segIdx]
        const overlapCost = overlapCount > 0 ? OVERLAP_PENALTY + stepLen * 0.5 : 0
        const nCell = ny * W + nx
        const crossCost = (isHoriz ? vNodeUsed[nCell] : hNodeUsed[nCell]) > 0 ? CROSS_PENALTY : 0

        const ng = gCur + stepLen + bendCost + boxCost + overlapCost + crossCost
        if (ng < dist[nState]) {
          dist[nState] = ng
          prev[nState] = state
          const h = Math.abs(xs[tx] - xs[nx]) + Math.abs(ys[ty] - ys[ny])
          heap.push({ f: ng + h, h, state: nState })
        }
      }
    }

    if (goalState === -1) {
      // Fallback: simple 3-segment staircase through stubs.
      polylines[si] = simplify([s.fromPort, s.fromStub, { x: s.fromStub.x, y: s.toStub.y }, s.toStub, s.toPort])
      continue
    }

    // Reconstruct grid cell sequence and mark usage.
    const cells: number[] = []
    let cur = goalState
    while (cur !== -1) {
      cells.push(cur >> 2)
      cur = prev[cur]
    }
    cells.reverse()

    const pts: Point[] = []
    for (let i = 0; i < cells.length; i++) {
      const c = cells[i]
      const iy = Math.floor(c / W)
      const ix = c - iy * W
      pts.push({ x: xs[ix], y: ys[iy] })
      if (i > 0) {
        const pc = cells[i - 1]
        const piy = Math.floor(pc / W)
        const pix = pc - piy * W
        if (piy === iy) {
          hUsed[iy * W + Math.min(pix, ix)]++
          hNodeUsed[c]++
          hNodeUsed[pc]++
        } else {
          vUsed[Math.min(piy, iy) * W + ix]++
          vNodeUsed[c]++
          vNodeUsed[pc]++
        }
      }
    }
    polylines[si] = simplify(pts)
  }

  return polylines
}

type InteriorSeg = {
  edgeIdx: number
  segIdx: number
  coord: number
  span0: number
  span1: number
  dirBefore: number
  dirAfter: number
  lo: number
  hi: number
}

type PinnedSeg = { coord: number; span0: number; span1: number }

/** Stage 3: separate parallel interior segments in the same corridor onto evenly spaced tracks. */
function separateTracks(boxes: readonly OrthoBox[], specs: readonly EdgeSpec[], polylines: Point[][], horizontal: boolean): void {
  const segs: InteriorSeg[] = []
  const pinned: PinnedSeg[] = []

  for (let ei = 0; ei < polylines.length; ei++) {
    const pts = polylines[ei]
    const m = pts.length - 1
    if (m < 1) continue
    const spec = specs[ei]

    for (let k = 0; k < m; k++) {
      const a = pts[k]
      const b = pts[k + 1]
      const isHoriz = Math.abs(a.y - b.y) < 1e-5
      if (isHoriz !== horizontal) continue
      const coord = horizontal ? a.y : a.x
      const span0 = horizontal ? Math.min(a.x, b.x) : Math.min(a.y, b.y)
      const span1 = horizontal ? Math.max(a.x, b.x) : Math.max(a.y, b.y)
      if (span1 - span0 < 1e-5) continue

      if (k === 0 || k === m - 1) {
        pinned.push({ coord, span0, span1 })
        continue
      }

      const prevPt = pts[k - 1]
      const nextPt = pts[k + 2]
      // Direction of the perpendicular leg at each end relative to this segment: -1 = towards smaller coord, +1 = towards larger coord.
      const dirBefore = horizontal ? sign(prevPt.y - coord) : sign(prevPt.x - coord)
      const dirAfter = horizontal ? sign(nextPt.y - coord) : sign(nextPt.x - coord)

      // Compute safe corridor bounds [lo, hi] so shifting this segment never crosses a box or inverts a stub.
      let lo = -Infinity
      let hi = Infinity
      for (const box of boxes) {
        const r = box.rect
        const bSpan0 = horizontal ? r.x : r.y
        const bSpan1 = horizontal ? r.x + r.width : r.y + r.height
        if (bSpan1 < span0 - 4 || bSpan0 > span1 + 4) continue
        const bMin = horizontal ? r.y : r.x
        const bMax = horizontal ? r.y + r.height : r.x + r.width
        if (bMax <= coord + 1) lo = Math.max(lo, bMax + BOX_CLEARANCE)
        if (bMin >= coord - 1) hi = Math.min(hi, bMin - BOX_CLEARANCE)
      }

      // Keep adjacent stubs at least MIN_STUB long when this segment is next to a port.
      if (k === 1) {
        const pCoord = horizontal ? spec.fromPort.y : spec.fromPort.x
        const out = horizontal ? OUT[spec.fromSide][1] : OUT[spec.fromSide][0]
        if (out > 0) lo = Math.max(lo, pCoord + MIN_STUB)
        else if (out < 0) hi = Math.min(hi, pCoord - MIN_STUB)
      }
      if (k === m - 2) {
        const pCoord = horizontal ? spec.toPort.y : spec.toPort.x
        const out = horizontal ? OUT[spec.toSide][1] : OUT[spec.toSide][0]
        if (out > 0) lo = Math.max(lo, pCoord + MIN_STUB)
        else if (out < 0) hi = Math.min(hi, pCoord - MIN_STUB)
      }

      // Never force a segment outside its own current coordinate if the corridor is already tighter than clearance.
      if (lo > coord) lo = coord
      if (hi < coord) hi = coord

      segs.push({ edgeIdx: ei, segIdx: k, coord, span0, span1, dirBefore, dirAfter, lo, hi })
    }
  }

  if (segs.length === 0) return

  // Nudge any single interior segment that sits right on top of a fixed stub/straight segment.
  if (pinned.length > 0) {
    for (const s of segs) {
      for (const p of pinned) {
        if (Math.abs(s.coord - p.coord) < TRACK_GAP && s.span0 < p.span1 + TRACK_GAP && p.span0 < s.span1 + TRACK_GAP) {
          const up = p.coord - TRACK_GAP
          const down = p.coord + TRACK_GAP
          const canUp = up >= s.lo
          const canDown = down <= s.hi
          let next = s.coord
          if (canUp && canDown) next = Math.abs(up - s.coord) <= Math.abs(down - s.coord) ? up : down
          else if (canUp) next = up
          else if (canDown) next = down
          next = round3(next)
          s.coord = next
          const pts = polylines[s.edgeIdx]
          if (horizontal) {
            pts[s.segIdx] = { x: pts[s.segIdx].x, y: next }
            pts[s.segIdx + 1] = { x: pts[s.segIdx + 1].x, y: next }
          } else {
            pts[s.segIdx] = { x: next, y: pts[s.segIdx].y }
            pts[s.segIdx + 1] = { x: next, y: pts[s.segIdx + 1].y }
          }
          break
        }
      }
    }
  }

  if (segs.length < 2) return

  // Build connected components of conflicting (close in coord AND overlapping/near in span) segments.
  const visited = new Uint8Array(segs.length)
  for (let i = 0; i < segs.length; i++) {
    if (visited[i] !== 0) continue
    const comp: number[] = []
    const queue = [i]
    visited[i] = 1
    while (queue.length > 0) {
      const u = queue.shift()!
      comp.push(u)
      const su = segs[u]
      for (let v = 0; v < segs.length; v++) {
        if (visited[v] !== 0) continue
        const sv = segs[v]
        if (Math.abs(su.coord - sv.coord) < TRACK_GAP && su.span0 < sv.span1 + TRACK_GAP && sv.span0 < su.span1 + TRACK_GAP) {
          visited[v] = 1
          queue.push(v)
        }
      }
    }
    if (comp.length < 2) continue

    // Order segments in the component to minimise crossings:
    // bias = dirBefore + dirAfter: -2 (both legs go to smaller coord) comes first, +2 comes last.
    // For equal bias, prefer nesting (wider spans or original coord order, then edgeIdx).
    comp.sort((a, b) => {
      const sa = segs[a]
      const sb = segs[b]
      const biasA = sa.dirBefore + sa.dirAfter
      const biasB = sb.dirBefore + sb.dirAfter
      if (biasA !== biasB) return biasA - biasB
      // Two Z-shapes (bias 0): check leg positions to avoid crossing.
      if (biasA === 0) {
        const pa = polylines[sa.edgeIdx]
        const pb = polylines[sb.edgeIdx]
        const aLoSpan = sa.dirBefore < 0 ? (horizontal ? pa[sa.segIdx].x : pa[sa.segIdx].y) : (horizontal ? pa[sa.segIdx + 1].x : pa[sa.segIdx + 1].y)
        const bLoSpan = sb.dirBefore < 0 ? (horizontal ? pb[sb.segIdx].x : pb[sb.segIdx].y) : (horizontal ? pb[sb.segIdx + 1].x : pb[sb.segIdx + 1].y)
        const aHiSpan = sa.dirBefore > 0 ? (horizontal ? pa[sa.segIdx].x : pa[sa.segIdx].y) : (horizontal ? pa[sa.segIdx + 1].x : pa[sa.segIdx + 1].y)
        const bHiSpan = sb.dirBefore > 0 ? (horizontal ? pb[sb.segIdx].x : pb[sb.segIdx].y) : (horizontal ? pb[sb.segIdx + 1].x : pb[sb.segIdx + 1].y)
        // Count crossings if a is placed at smaller coord than b vs vice versa.
        const aBeforeB = (bLoSpan > sa.span0 && bLoSpan < sa.span1 ? 1 : 0) + (aHiSpan > sb.span0 && aHiSpan < sb.span1 ? 1 : 0)
        const bBeforeA = (aLoSpan > sb.span0 && aLoSpan < sb.span1 ? 1 : 0) + (bHiSpan > sa.span0 && bHiSpan < sa.span1 ? 1 : 0)
        if (aBeforeB !== bBeforeA) return aBeforeB - bBeforeA
      }
      if (Math.abs(sa.coord - sb.coord) > 1e-6) return sa.coord < sb.coord ? -1 : 1
      return sa.edgeIdx - sb.edgeIdx
    })

    // Pack non-overlapping spans onto the same track where possible.
    const tracks: InteriorSeg[][] = []
    const trackOf = new Map<number, number>()
    for (const idx of comp) {
      const s = segs[idx]
      let placed = -1
      for (let t = 0; t < tracks.length; t++) {
        const conflicts = tracks[t].some(other => s.span0 < other.span1 + TRACK_GAP && other.span0 < s.span1 + TRACK_GAP)
        if (!conflicts) {
          placed = t
          break
        }
      }
      if (placed === -1) {
        placed = tracks.length
        tracks.push([])
      }
      tracks[placed].push(s)
      trackOf.set(idx, placed)
    }

    const trackCount = tracks.length
    if (trackCount < 2) continue

    // Compute corridor bounds and centre for the component.
    let lo = -Infinity
    let hi = Infinity
    let sum = 0
    for (const idx of comp) {
      const s = segs[idx]
      lo = Math.max(lo, s.lo)
      hi = Math.min(hi, s.hi)
      sum += s.coord
    }
    const mid = sum / comp.length
    if (lo > hi) {
      lo = mid
      hi = mid
    }

    const needed = (trackCount - 1) * TRACK_GAP
    const avail = hi - lo
    const coords: number[] = []
    if (avail >= needed) {
      let start = mid - needed / 2
      if (start < lo) start = lo
      if (start + needed > hi) start = hi - needed
      for (let t = 0; t < trackCount; t++) coords.push(round3(start + t * TRACK_GAP))
    } else {
      const step = avail / (trackCount - 1)
      for (let t = 0; t < trackCount; t++) coords.push(round3(lo + t * step))
    }

    for (const idx of comp) {
      const s = segs[idx]
      const c = coords[trackOf.get(idx)!]
      const pts = polylines[s.edgeIdx]
      if (horizontal) {
        pts[s.segIdx] = { x: pts[s.segIdx].x, y: c }
        pts[s.segIdx + 1] = { x: pts[s.segIdx + 1].x, y: c }
      } else {
        pts[s.segIdx] = { x: c, y: pts[s.segIdx].y }
        pts[s.segIdx + 1] = { x: c, y: pts[s.segIdx + 1].y }
      }
    }
  }
}

/** Stage 4: format a simplified orthogonal polyline as a rounded SVG path and find its label midpoint. */
export function buildOrthoPath(vertices: readonly Point[], cornerRadius = CORNER_RADIUS): OrthoPath {
  const pts = simplify(vertices)
  if (pts.length === 0) return { path: '', x: 0, y: 0, points: [] }
  if (pts.length === 1) return { path: `M${pts[0].x} ${pts[0].y}`, x: pts[0].x, y: pts[0].y, points: pts }

  let path = `M${pts[0].x} ${pts[0].y}`
  const last = pts.length - 1
  for (let i = 1; i < last; i++) {
    const a = pts[i - 1]
    const b = pts[i]
    const c = pts[i + 1]
    const before = Math.abs(b.x - a.x) + Math.abs(b.y - a.y)
    const after = Math.abs(c.x - b.x) + Math.abs(c.y - b.y)
    const r = Math.min(cornerRadius, before / 2, after / 2)
    if (r <= 0 || (a.x === b.x && b.x === c.x) || (a.y === b.y && b.y === c.y)) {
      path += `L${b.x} ${b.y}`
      continue
    }
    const enter = pt(b.x - sign(b.x - a.x) * r, b.y - sign(b.y - a.y) * r)
    const leave = pt(b.x + sign(c.x - b.x) * r, b.y + sign(c.y - b.y) * r)
    path += `L${enter.x} ${enter.y}Q${b.x} ${b.y} ${leave.x} ${leave.y}`
  }
  path += `L${pts[last].x} ${pts[last].y}`

  // Place the label at the midpoint of the longest segment (tie-break: closest to the middle of total length).
  let total = 0
  const segLens: number[] = []
  for (let i = 0; i < last; i++) {
    const len = Math.abs(pts[i + 1].x - pts[i].x) + Math.abs(pts[i + 1].y - pts[i].y)
    segLens.push(len)
    total += len
  }
  let bestIdx = 0
  let bestLen = -1
  let bestMidDist = Infinity
  let acc = 0
  for (let i = 0; i < segLens.length; i++) {
    const len = segLens[i]
    const midDist = Math.abs(acc + len / 2 - total / 2)
    if (len > bestLen + 1e-6 || (Math.abs(len - bestLen) <= 1e-6 && midDist < bestMidDist)) {
      bestLen = len
      bestMidDist = midDist
      bestIdx = i
    }
    acc += len
  }
  const lx = round3((pts[bestIdx].x + pts[bestIdx + 1].x) / 2)
  const ly = round3((pts[bestIdx].y + pts[bestIdx + 1].y) / 2)
  return { path, x: lx, y: ly, points: pts }
}

/** Route all right-angled edges in a view together so ports spread cleanly, boxes are avoided and parallel segments stay separated. */
export function routeOrthogonal(boxes: readonly OrthoBox[], edges: readonly OrthoEdge[]): Map<string, OrthoPath> {
  const result = new Map<string, OrthoPath>()
  if (edges.length === 0 || boxes.length === 0) return result

  const boxMap = new Map<string, OrthoBox>()
  for (const b of boxes) boxMap.set(b.id, b)

  const specs = assignPorts(boxMap, edges)
  if (specs.length === 0) return result

  const polylines = routeOnGrid(boxes, specs)
  separateTracks(boxes, specs, polylines, true)
  separateTracks(boxes, specs, polylines, false)

  for (let i = 0; i < specs.length; i++) {
    result.set(specs[i].edge.id, buildOrthoPath(polylines[i]))
  }
  return result
}
