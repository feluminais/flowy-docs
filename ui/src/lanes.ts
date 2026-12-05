import { getBezierPath, getSmoothStepPath, getStraightPath, Position } from '@xyflow/react'
import type { LineStyle } from '../../src/core/model.ts'
import type { Point } from '../../src/core/heads.ts'
import { isLaned, laneGeometry, REST, SPREAD } from '../../src/core/lanes.ts'
import type { LaneBox, Pose, Slot } from '../../src/core/lanes.ts'
import { buildOrthoPath, routeOrthogonal } from '../../src/core/ortho.ts'
import type { OrthoBox, OrthoEdge, OrthoPath } from '../../src/core/ortho.ts'
import { lineEnds, lineId, ports } from './graph.ts'
import type { Outline, Rect } from './graph.ts'

export { REST, SPREAD }
export type { Pose, Slot }

/**
 * The lane store: the one place in the browser that makes the path of a line between two shapes. The line itself, the label that sits on it, the pipe a step runs along, the
 * stream of an open channel, the traffic and the mark of a group all ask it, so they cannot disagree about where a line is. The desktop reader has the same thing in one place
 * (`LaneStore.PathFor`, a twin to this one).
 *
 * A lane is asked for by its strand id (the id of the line the reader draws: an edge's id until a project draws a line for each connection, see View.strands in core), the style of
 * lines, the shapes at its two ends and a pose (what the lane is doing: at rest, or spread, or parted around a lit lane). The answer is the SVG path from the first shape to the
 * second and the middle of the line, where its label sits. Both stay the same object while the shapes stay where they are, so a reader that asks on every draw gets the same
 * lane back and has nothing new to work out.
 *
 * A line that is one of several of a pair (it has a `slot`, see View.strands and src/core/lanes.ts) is a lane beside the others, in the project's line style (straight, curved or
 * right-angled; a pair whose shapes do not face each other with room between them has straight lanes in every style); a line that is alone between its two shapes is drawn as it
 * always was. A pose says how far the lanes of its pair are spread; the lanes of a pair parted around a lit lane are the same question
 * with the lit lane in the pose. A lone line has nothing to spread, so every pose gives its rest path.
 */

/**
 * A lane: the SVG path data from the first shape to the second, and the middle of it, where the label sits. A lane of a pair of several lines also has the points the path is made of,
 * for the pointer to be asked which lane it is on.
 */
export type Lane = { readonly path: string; readonly x: number; readonly y: number; readonly points?: readonly Point[] }

/** A shape at one end of a lane: its id, where it is, and the outline the lane meets. */
export type LaneEnd = LaneBox

const SIDES = { top: Position.Top, right: Position.Right, bottom: Position.Bottom, left: Position.Left }

/** The SVG path and the label's place for one line in the given style, from the first shape to the second. */
function draw(style: LineStyle, a: Rect, b: Rect, edgeA: Outline, edgeB: Outline): Lane {
  if (style === 'straight') {
    const [from, to] = lineEnds(a, b, edgeA, edgeB)
    const [path, x, y] = getStraightPath({ sourceX: from.x, sourceY: from.y, targetX: to.x, targetY: to.y })
    return { path, x, y }
  }
  const p = ports(a, b, edgeA, edgeB)
  const ends = {
    sourceX: p.from.x, sourceY: p.from.y, sourcePosition: SIDES[p.fromSide],
    targetX: p.to.x, targetY: p.to.y, targetPosition: SIDES[p.toSide],
  }
  const [path, x, y] = style === 'curved' ? getBezierPath(ends) : getSmoothStepPath({ ...ends, borderRadius: 8 })
  return { path, x, y }
}

/** How a pose is told from another in the store's keys. */
const poseKey = (pose: Pose): string => (pose === REST || (pose.s === 0 && pose.lam.every(l => l === 0)) ? '' : `${pose.s}:${pose.lam.join(',')}`)

/** How a slot is told from another in the store's keys. A lone line has none; a trunk and the lines of an open one add where the trunks are and how many lines each lane holds. */
const slotKey = (slot: Slot | undefined): string =>
  slot === undefined || !isLaned(slot) ? '' : `${slot.lane}/${slot.lanes}/${slot.back}${slot.stack ? `/s${slot.stack.join('.')}` : ''}${slot.fan ? `/f${slot.fan.join('.')}/${slot.within ?? 0}` : ''}`

const sameRect = (a: Rect, b: Rect): boolean => a.x === b.x && a.y === b.y && a.width === b.width && a.height === b.height

/** What a lane was worked out from: the lane stays good for as long as all of this is the same. */
type Held = { a: Rect; b: Rect; edgeA: Outline; edgeB: Outline; lane: Lane }

/** More lanes than this in one store and it starts again, so a canvas that is made again with new ids many times over does not keep every line it ever drew. */
const MOST = 20000

export type LaneStore = {
  /**
   * The lane for `strand` (undefined where the caller has no strand id: the pair's own id, which is also the id of the line the reader draws for the pair) in `style`, in `pose`. A line that runs
   * the other way between the same two shapes is another lane: its path starts at the other shape. With a `slot` of a pair of two lines or more the lane is the one it is among them, in `style`.
   */
  laneFor(strand: string | undefined, style: LineStyle, from: LaneEnd, to: LaneEnd, pose?: Pose, slot?: Slot): Lane
  /**
   * Pre-route all right-angled lone lines of a view together so ports spread cleanly, boxes are avoided and parallel segments stay separated.
   * No-op when the boxes and edges have not changed since the last call.
   */
  setOrthoScene(boxes: readonly OrthoBox[], edges: readonly OrthoEdge[]): void
  /** Drop the current right-angled scene routes. */
  clearOrthoScene(): void
}

type RoutedEntry = { from: string; to: string; route: OrthoPath }

export function createLaneStore(): LaneStore {
  let held = new Map<string, Held>()
  let orthoKey = ''
  let orthoBoxes = new Map<string, Rect>()
  let orthoById = new Map<string, RoutedEntry>()
  let orthoByPair = new Map<string, RoutedEntry>()

  const orthoFor = (strand: string | undefined, from: LaneEnd, to: LaneEnd): Lane | undefined => {
    const ba = orthoBoxes.get(from.id)
    const bb = orthoBoxes.get(to.id)
    if (!ba || !bb || !sameRect(ba, from.rect) || !sameRect(bb, to.rect)) return undefined
    const entry = (strand !== undefined ? orthoById.get(strand) : undefined)
      ?? orthoByPair.get(`${from.id}\u0001${to.id}`)
      ?? orthoByPair.get(lineId(from.id, to.id))
    if (!entry) return undefined
    if (entry.from === from.id && entry.to === to.id) return entry.route
    if (entry.from === to.id && entry.to === from.id) return buildOrthoPath([...entry.route.points].reverse())
    return undefined
  }

  return {
    setOrthoScene(boxes, edges) {
      const sig = `${boxes.map(b => `${b.id}:${b.rect.x},${b.rect.y},${b.rect.width},${b.rect.height}`).join('|')}#${edges.map(e => `${e.id}:${e.from}>${e.to}`).join('|')}`
      if (sig === orthoKey) return
      orthoKey = sig
      orthoBoxes = new Map(boxes.map(b => [b.id, { ...b.rect }]))
      const routed = routeOrthogonal(boxes, edges)
      orthoById = new Map()
      orthoByPair = new Map()
      for (const e of edges) {
        const route = routed.get(e.id)
        if (!route) continue
        const entry: RoutedEntry = { from: e.from, to: e.to, route }
        orthoById.set(e.id, entry)
        const dirKey = `${e.from}\u0001${e.to}`
        if (!orthoByPair.has(dirKey)) orthoByPair.set(dirKey, entry)
        const pairKey = lineId(e.from, e.to)
        if (!orthoByPair.has(pairKey)) orthoByPair.set(pairKey, entry)
      }
      // Drop cached angled lone paths so callers pick up the new view routes.
      for (const key of [...held.keys()]) {
        if (key.includes('\u0001angled\u0001')) held.delete(key)
      }
    },
    clearOrthoScene() {
      if (orthoKey === '') return
      orthoKey = ''
      orthoBoxes = new Map()
      orthoById = new Map()
      orthoByPair = new Map()
      for (const key of [...held.keys()]) {
        if (key.includes('\u0001angled\u0001')) held.delete(key)
      }
    },
    laneFor(strand, style, from, to, pose = REST, slot) {
      const key = `${strand ?? lineId(from.id, to.id)}\u0001${from.id}\u0001${to.id}\u0001${style}\u0001${poseKey(pose)}\u0001${slotKey(slot)}`
      const found = held.get(key)
      if (found && sameRect(found.a, from.rect) && sameRect(found.b, to.rect) && found.edgeA === from.edge && found.edgeB === to.edge) return found.lane
      if (held.size >= MOST) held = new Map()
      const lane = isLaned(slot)
        ? laneGeometry(from, to, slot, pose, style)
        : (style === 'angled' ? orthoFor(strand, from, to) : undefined) ?? draw(style, from.rect, to.rect, from.edge, to.edge)
      // The rects are copied: a caller may go on moving the object it passed.
      held.set(key, { a: { ...from.rect }, b: { ...to.rect }, edgeA: from.edge, edgeB: to.edge, lane })
      return lane
    },
  }
}

/** The store every reader draws from. */
export const lanes: LaneStore = createLaneStore()
