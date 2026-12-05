import type { Edge, FitViewOptions, Node, Viewport, XYPosition } from '@xyflow/react'
import type { Problem } from '../../src/core/problem.ts'
import { lineKey } from '../../src/core/failures.ts'
import type { Mark } from '../../src/core/failures.ts'
import type { BoxTraffic } from '../../src/core/perf/types.ts'
import type { StateMark } from '../../src/core/states.ts'
import { kindName } from '../../src/core/kinds.ts'
import type { KindId } from '../../src/core/kinds.ts'
import { iconData } from '../../src/core/look.ts'
import type { FlowyObject, Model } from '../../src/core/model.ts'
import { childCount, computeView, nameOf, placeEnds } from '../../src/core/views.ts'
import type { Strand, Trunk } from '../../src/core/views.ts'
import { strandCandidates } from '../../src/core/strands.ts'
import { drawnView, openTrunks, pairsOpenedBy } from '../../src/core/trunks.ts'
import type { LineStyle } from '../../src/core/model.ts'
import { BOX, arrange, membersOf, spotsOf, tangle, untangle } from '../../src/core/layout.ts'
import { HIT_WIDTH, leaveAt, ports, slotsOf } from '../../src/core/lanes.ts'
import type { Outline, PortSide, Rect } from '../../src/core/lanes.ts'
import type { Region } from '../../src/core/layout.ts'

// The layout moved to src/core so the MCP server can run it too; the page keeps importing it from here.
export { BOX, arrange, membersOf, tangle, untangle }
export type { Region }

/** A node's size as the browser measured it, or BOX until it has. */
export const sizeOf = (n: { measured?: { width?: number; height?: number } }) =>
  ({ width: n.measured?.width ?? BOX.width, height: n.measured?.height ?? BOX.height })
/** Width of the details panel to begin with: you can drag it wider or narrower. Keep in sync with .panel in style.css. */
export const PANEL = 380
/** Width of the navigator panel on the left to begin with. Keep in sync with .navpanel in style.css. */
export const NAV = 320


/**
 * `inside`: how many boxes sit right inside this one (0: it doesn't open). `perf`: how strained it is at a load. `fail`: the worst failure mode it carries, and how many.
 * `state`: the state it is in (or holds, when `inside`), at the stop on show; a shape that is Running has none.
 * `snap`: the state changes at once, with none of the fade a change usually has (a slider of a run is being dragged).
 */
export type BoxData = { object: FlowyObject; inside: number; icon: string; perf?: BoxTraffic; fail?: Mark; state?: StateMark; snap?: boolean }
export type BoxNode = Node<BoxData, 'box'>

/**
 * A flow on the canvas: where each step lands in the view (placeEnds, null if it can't be shown), and
 * the step to light up. Without `step` or `steps` the flow's boxes are there but nothing is lit or dimmed.
 * `steps` lights several at once (a parallel stop); `faint` draws steps as dashed, faint lanes (the lanes of a
 * branch this stop is not in) without lighting their boxes. `strands`, where a project draws a line for each connection, is the line each step rides (the id of
 * its strand, see strandOf; undefined for a step that rides none); without it a step rides the first line that runs its way.
 */
export type Playing = { ends: ([string, string] | null)[]; step?: number; steps?: number[]; faint?: number[]; also?: string[]; strands?: (string | undefined)[] }

/** Whether an edge is one a flow step added (it has no connection of its own), so a click on it opens no panel. */
export const isStepLine = (id: string): boolean => /^(step|lane)(-\d+)?$/.test(id)

/**
 * What a screen reader says for a line: the two shapes by name, and the line's label ("Customer app to Order API, REST"), not the ids React Flow
 * would read. A line with connections both ways says "and" ("Ordering and Back office, 4 connections"). A line whose connections share a kind ends with its name ("Management to Linux, Request then stream").
 */
export const lineName = (model: Model, from: string, to: string, label?: string, both?: boolean, kind?: KindId): string =>
  `${nameOf(model, from)} ${both ? 'and' : 'to'} ${nameOf(model, to)}${label ? `, ${label}` : ''}${kind === undefined ? '' : `, ${kindName(kind)}`}`

/**
 * What a screen reader says for a line of a pair that has several ("2 of 5, from Management to UI, Scan results, Request and reply"): its place among them, the way it runs, its label
 * and its kind. A trunk (several lines stacked as one) says how many connections it holds in place of a label. A line alone between its two shapes is named as lineName names it.
 * `at` is its place among the lines drawn for the pair when that is not its lane (the lines of an open trunk share one).
 */
export function strandName(model: Model, s: Strand, at: { index: number; of: number } = { index: s.lane, of: s.lanes }): string {
  if (at.of < 2 && s.trunk === undefined) return lineName(model, s.from, s.to, s.label, false, s.kind)
  const what = s.trunk === undefined ? s.label : `${s.trunk.size} connections`
  return `${at.of < 2 ? '' : `${at.index + 1} of ${at.of}, `}from ${nameOf(model, s.from)} to ${nameOf(model, s.to)}${what ? `, ${what}` : ''}${s.kind === undefined ? '' : `, ${kindName(s.kind)}`}`
}

/** The core's lineKey; App.tsx still calls it lineId. */
export const lineId = lineKey

const classes = (...names: (string | false | undefined)[]) => names.filter(Boolean).join(' ') || undefined


/**
 * The React Flow nodes and edges for one view. A box keeps its layout.yaml position; the rest are
 * placed by `place` (dagre, then untangled), moved down past any saved box they would
 * cover. While a flow plays, the current step's two boxes and its line stay lit and everything else
 * is dimmed. A step with no line that runs its way gets a dashed one. Boxes only the flow uses join for the
 * whole flow, as outsiders, so nothing moves between steps. Boxes and lines with problems get the
 * class "problem". Boxes in `states` (the marks of the stop on show, see marksOf) carry their state. Lines keep their labels here; focusEdges decides which to show.
 *
 * Where a project draws a line for each connection and a pair has more than fit across its shapes, its lines are folded into trunks (see drawnView, which needs the `style` the lines are
 * drawn in). `drawing.opened` is the line selected, the id of a line or of a pair: the trunks of its pair are drawn as the lines they stand for (see openTrunks), unless a step
 * plays on the pair.
 */
export type Drawing = { style?: LineStyle; opened?: string }

export function toGraph(model: Model, view: string, playing?: Playing, problems: Problem[] = [], states: Record<string, StateMark> = {}, drawing: Drawing = {}): { nodes: BoxNode[]; edges: Edge[]; members: string[] } {
  const computed = computeView(model, view)
  const folding = drawnView(model, view, drawing.style, computed)
  const { members, outsiders, edges } = computed
  const flowBoxes = (playing?.ends ?? []).flatMap(e => e ?? [])
  const boxes = [...new Set([...members, ...outsiders, ...flowBoxes])]
  const stepsLit = playing?.steps ?? (playing?.step === undefined ? undefined : [playing.step])
  const dimming = stepsLit !== undefined
  const placedAt = (i: number) => playing?.ends[i] ?? undefined
  const litSteps = (stepsLit ?? []).filter(i => placedAt(i) !== undefined)
  const litEnds = litSteps.map(i => placedAt(i)!)
  const litBoxes = new Set([...litEnds.flat(), ...(playing?.also ?? [])]) // `also`: a shape that takes a request off a line is lit with the step
  const at = spotsOf(model, view, computed, boxes)

  const badBoxes = new Set(problems.flatMap(p => (p.id === undefined ? [] : [p.id])))
  const badLines = new Set(problems.flatMap(p => {
    const c = p.connection === undefined ? undefined : model.connections[p.connection]
    const ends = c && placeEnds(model, view, c.from, c.to)
    return ends ? [lineKey(...ends)] : []
  }))
  // Where a project draws a line for each connection, a step rides one of the pair's lines: the one it names (see strandOf), else the first that runs its way. A line folded into a trunk is the trunk.
  const folded = folding.view.strands
  const strandAt = (i: number): string | undefined => {
    if (folded === undefined) return undefined
    if (playing?.strands !== undefined) return playing.strands[i] === undefined ? undefined : folding.stands.get(playing.strands[i]!) ?? playing.strands[i]
    const e = placedAt(i)
    const id = e ? strandCandidates(computed, e)[0]?.id : undefined
    return id === undefined ? undefined : folding.stands.get(id) ?? id
  }
  // A step rides a line that runs its way, or one with connections both ways. Against a one-way line it gets a dashed one, so no arrow points against it.
  const runs = new Set(edges.flatMap(e => (e.both ? [`${e.from}>${e.to}`, `${e.to}>${e.from}`] : [`${e.from}>${e.to}`])))
  const rides = ([from, to]: [string, string], i: number) => (folded === undefined ? runs.has(`${from}>${to}`) : strandAt(i) !== undefined)
  const litLines = new Set(litSteps.filter(i => rides(placedAt(i)!, i)).map(i => lineKey(...placedAt(i)!)))
  const isLit = (from: string, to: string) => litLines.has(lineKey(from, to))
  const litStrands = new Set(litSteps.flatMap(i => strandAt(i) ?? []))
  // The pairs of several lines that a step rides: their other lines are its kin, faded a little less than the lines of other pairs (see KIN_OPACITY).
  const litPairs = new Set((folded ?? []).filter(s => s.lanes > 1 && litStrands.has(s.id)).map(s => s.pair))
  const faintSteps = (playing?.faint ?? []).flatMap(i => {
    const e = placedAt(i)
    return e ? [{ i, e }] : []
  })
  const faintLines = new Set(faintSteps.filter(f => rides(f.e, f.i)).map(f => lineKey(...f.e)))
  const faintStrands = new Set(faintSteps.flatMap(f => strandAt(f.i) ?? []))
  const badConnections = new Set(problems.flatMap(p => (p.connection === undefined ? [] : [p.connection])))
  const isFaint = (from: string, to: string) => faintLines.has(lineKey(from, to))
  const inView = new Set(members)
  const nodes = boxes.map((id): BoxNode => ({
    id,
    type: 'box',
    position: at.get(id)!,
    data: { object: model.objects[id], inside: childCount(model, id), icon: iconData(model, model.objects[id]), ...(Object.hasOwn(states, id) ? { state: states[id] } : {}) },
    className: classes(!inView.has(id) && 'outsider', dimming && (litBoxes.has(id) ? 'lit' : 'dim'), badBoxes.has(id) && 'problem'),
  }))
  // A lit line draws over the faded boxes (zIndex). Its arrowheads are drawn by Line, in the line's own colour in every state.
  const litLine = { zIndex: 1 } as const
  // The lines to draw: the trunks as they are, but a selected pair's open into the lines they stand for (and not while a step plays on the pair, which wins over its selection).
  const playingPairs = new Set((folded ?? []).filter(s => litStrands.has(s.id) || faintStrands.has(s.id)).map(s => s.pair))
  const opened = pairsOpenedBy(computed.strands ?? [], drawing.opened)
  for (const pair of playingPairs) opened.delete(pair)
  const strands = folded === undefined ? undefined : openTrunks(folded, new Map((computed.strands ?? []).map(s => [s.id, s])), opened)
  const slots = strands === undefined ? undefined : slotsOf(strands)
  // How many lines are drawn for each pair, and the place of each among them.
  const shown = new Map<string, number>()
  const place = new Map<string, number>()
  for (const s of strands ?? []) {
    place.set(s.id, shown.get(s.pair) ?? 0)
    shown.set(s.pair, (shown.get(s.pair) ?? 0) + 1)
  }
  const lines: Edge[] = strands !== undefined ? strands.map(s => {
    const lit = dimming && litStrands.has(s.id)
    const several = shown.get(s.pair)! > 1
    return {
      id: s.id,
      type: 'line',
      source: s.from,
      target: s.to,
      label: s.label || undefined,
      ariaLabel: strandName(model, s, { index: place.get(s.id)!, of: shown.get(s.pair)! }),
      // The lanes of a pair are a hit strip each, as wide as they are apart (a lone line keeps React Flow's usual strip).
      ...(several ? { interactionWidth: HIT_WIDTH } : {}),
      // `pair` is the id of the pair's one merged line, which everything about a pair (traffic, failure marks, a compared flow) keeps using; `slot` is the place among the lanes. `lanes` is
      // how many lines are drawn for the pair. A trunk says what it holds (`trunk`: how many connections, and the ids of its lines, which a pointer on one of them lights it by).
      data: { pair: s.pair, lanes: shown.get(s.pair), slot: slots!.get(s.id), ...(s.kind ? { kind: s.kind } : {}), ...(s.look ? { look: s.look } : {}), ...(s.trunk ? { trunk: s.trunk } : {}) },
      // How much a line stays: the line a step rides (`active`) over a line of the flow's other branches (`lane`, 0.55), over the other lines of the pair a step rides (`kin`, 0.35), over the rest (`dim`, 0.15).
      // A lit line with neighbours is `several`, which has its own floor when its step times out.
      className: classes(dimming && (lit ? 'active' : faintStrands.has(s.id) ? 'lane' : litPairs.has(s.pair) ? 'kin' : 'dim'), lit && several && 'several', s.connections.some(i => badConnections.has(i)) && 'problem'),
      ...(lit ? litLine : {}),
    }
  }) : edges.map(e => {
    const lit = dimming && isLit(e.from, e.to)
    return {
      id: lineKey(e.from, e.to),
      type: 'line',
      source: e.from,
      target: e.to,
      label: e.label || undefined,
      ariaLabel: lineName(model, e.from, e.to, e.label, e.both, e.kind),
      // Connections both ways: an arrowhead at each end. A look (see mergedLook): the line's pattern and marks. Line draws both.
      ...(e.both || e.look || e.kind ? { data: { ...(e.both ? { both: true } : {}), ...(e.kind ? { kind: e.kind } : {}), ...(e.look ? { look: e.look } : {}) } } : {}),
      className: classes(dimming && (lit ? 'active' : isFaint(e.from, e.to) ? 'lane' : 'dim'), badLines.has(lineKey(e.from, e.to)) && 'problem'),
      ...(lit ? litLine : {}),
    }
  })
  // A one-box step lights its box, no line. A step with no line it can ride gets a dashed line, and so does a faint one.
  const drawn = new Set<string>()
  litEnds.forEach((e, n) => {
    const id = lineKey(e[0], e[1])
    if (e[0] === e[1] || rides(e, litSteps[n]) || drawn.has(id)) return
    drawn.add(id)
    lines.push({ id: n === 0 ? 'step' : `step-${n}`, type: 'line', source: e[0], target: e[1], ariaLabel: lineName(model, e[0], e[1]), className: 'step', ...litLine })
  })
  for (const { i, e } of faintSteps) {
    const id = lineKey(e[0], e[1])
    if (e[0] === e[1] || rides(e, i) || drawn.has(id)) continue
    drawn.add(id)
    lines.push({ id: `lane-${i}`, type: 'line', source: e[0], target: e[1], ariaLabel: lineName(model, e[0], e[1]), className: 'lane' })
  }
  return { nodes, edges: lines, members }
}

/**
 * The pair a line belongs to: the id of the pair's one merged line, which is the line's own id except where a project draws a line for each connection (its `data.pair`).
 * Everything about a pair (the widths of traffic, the failure marks, the halo of a compared flow) is kept by it.
 */
export const pairOf = (e: { id: string; data?: Record<string, unknown> }): string => (typeof e.data?.pair === 'string' ? e.data.pair : e.id)

/** Whether the line `e` is a trunk that stands for the line `id`. */
export const inTrunk = (e: { data?: Record<string, unknown> }, id: string | undefined): boolean => id !== undefined && (e.data?.trunk as Trunk | undefined)?.members.includes(id) === true

/** Whether `id` is the id of a line of the pair `pair`: a strand's id starts with its pair's, then a bar (see strandsOf in src/core/views.ts). */
export const inPair = (id: string, pair: string): boolean => id.startsWith(`${pair}|`)

/**
 * Lines stay quiet. A label shows only on a line you point at or select, on the lines of the
 * selected box, and on the line a flow has lit. When a box is selected its lines stand out and
 * the others fade (class "faint"). The line pointed at, on the canvas or in a box's panel, stands
 * out from those too (class "hover").
 *
 * Where a pair has several lines side by side, the pair is spread (`data.spread`: the lanes widen so every label fits) while it is selected, or a line of it, or a box
 * on it, or keyboard focus is on one of its lines (`focus.focused`); a step playing on the pair wins over all of those. The label of every line of a spread pair shows. A line
 * pointed at shows its own label, and its pair does not move under the pointer. `focus.line` is the line selected: the id of a line, or of a pair (all its lines are selected).
 * A trunk (see Trunk) is pointed at and selected by any of the lines it stands for, since a panel names those.
 */
export function focusEdges(edges: Edge[], focus: { box?: string; line?: string; hover?: string; focused?: string }): Edge[] {
  const pairIn = (id: string | undefined) => (id === undefined ? undefined : pairOf(edges.find(e => e.id === id || inTrunk(e, id)) ?? { id }))
  const [selectedPair, focusedPair] = [pairIn(focus.line), pairIn(focus.focused)]
  const playingOn = new Set(edges.filter(e => e.className?.includes('active')).map(pairOf))
  return edges.map(e => {
    const touches = e.source === focus.box || e.target === focus.box
    const pair = pairOf(e)
    const several = typeof e.data?.lanes === 'number' && e.data.lanes > 1
    const together = touches || (e.data?.pair !== undefined && (pair === selectedPair || pair === focusedPair))
    const hovered = e.id === focus.hover || inTrunk(e, focus.hover) || (e.data?.pair !== undefined && pair === focus.hover)
    const shown = together || e.id === focus.line || inTrunk(e, focus.line) || hovered || e.className?.includes('active')
    return {
      ...e,
      label: shown ? e.label : undefined,
      data: { ...e.data, label: e.label, ...(several && together && !playingOn.has(pair) ? { spread: true } : {}) }, // what a line shows when it is pointed at (see Line)
      selected: e.id === focus.line || inTrunk(e, focus.line) || (e.data?.pair !== undefined && focus.line === pair),
      className: classes(e.className, focus.box !== undefined && !touches && 'faint', hovered && 'hover'),
    }
  })
}

// Where a line leaves a shape, and the ports of a curved or right-angled line, moved to src/core/lanes.ts, which lays out the lines of a pair side by side and needs them too; the page keeps importing them from here.
export { leaveAt, ports }
export type { Outline, Rect }
export type Side = PortSide

/** Where a straight line between the centres of two shapes leaves one and enters the other. A shape without an `edge` is the box itself. */
export function lineEnds(a: Rect, b: Rect, edgeA: Outline = [], edgeB: Outline = []): [XYPosition, XYPosition] {
  const centre = (r: Rect) => ({ x: r.x + r.width / 2, y: r.y + r.height / 2 })
  const leave = (from: Rect, edge: Outline, to: Rect): XYPosition => {
    const c = centre(from)
    const dx = centre(to).x - c.x
    const dy = centre(to).y - c.y
    return dx === 0 && dy === 0 ? c : leaveAt(from, edge, dx, dy)
  }
  return [leave(a, edgeA, b), leave(b, edgeB, a)]
}

/**
 * How far inside the shape drawn in `r` the point (x, y) is: positive inside, 0 on the outline, negative outside (close to the distance from it).
 * The shape is its outline, or the box itself when `edge` is empty. A line that runs behind a shape is covered by it, and traffic on that line
 * goes dim as its depth grows (see `behind` in traffic.ts).
 */
export function depthIn(r: Rect, edge: Outline, x: number, y: number): number {
  if (edge.length === 0) return Math.min(x - r.x, r.x + r.width - x, y - r.y, r.y + r.height - y)
  // The outline is convex, so the depth is the point's distance from the nearest side, on the inner side, whichever way the outline winds.
  let area = 0
  for (let i = 0; i < edge.length; i++) {
    const [px, py] = edge[i]
    const [qx, qy] = edge[(i + 1) % edge.length]
    area += px * qy - qx * py
  }
  const inward = area < 0 ? -1 : 1
  let depth = Infinity
  for (let i = 0; i < edge.length; i++) {
    const [px, py] = edge[i]
    const [qx, qy] = edge[(i + 1) % edge.length]
    const cross = (qx - px) * (y - r.y - py) - (qy - py) * (x - r.x - px)
    depth = Math.min(depth, (inward * cross) / Math.hypot(qx - px, qy - py))
  }
  return depth
}

/**
 * The path of a recursion's loop pipe for a box: it leaves the shape's outline on the right a little above the middle, swings out
 * to the right (about 70 px) and comes back in a little below the middle. Starting and ending on the outline keeps it attached to
 * a diamond or an ellipse as much as to a rectangle.
 */
export function loopAround(r: Rect, edge: Outline = []): string {
  const start = leaveAt(r, edge, r.width / 2, -r.height * 0.22)
  const end = leaveAt(r, edge, r.width / 2, r.height * 0.22)
  const reach = 90 // the control points sit this far out, so the curve itself bulges about three quarters of it
  return `M${start.x} ${start.y}C${start.x + reach} ${start.y - 40} ${end.x + reach} ${end.y + 40} ${end.x} ${end.y}`
}

/** The frame around a view's own boxes: their bounding box plus `pad` on every side. */
export function frameAround(rects: Rect[], pad = 28): Rect {
  const x = Math.min(...rects.map(r => r.x)) - pad
  const y = Math.min(...rects.map(r => r.y)) - pad
  const right = Math.max(...rects.map(r => r.x + r.width)) + pad
  const bottom = Math.max(...rects.map(r => r.y + r.height)) + pad
  return { x, y, width: right - x, height: bottom - y }
}

export const FRAME = '~frame' // ids can't hold a ~, so this never clashes with a box
export type FrameNode = Node<{ name: string; onOpen?: () => void }, 'frame'>

/**
 * The frame named `name` around a view's own boxes. It takes no clicks: React Flow sets pointer-events
 * on every node while the canvas has click handlers, and only the node's own style wins over that, so
 * a click on the blank space inside still reaches the canvas. Only its outline and its name take a click (see
 * Frame in Box.tsx), which calls `onOpen`: a click on the system you are inside. Its size is given as measured
 * too, or React Flow forgets it on every render and Camera waits for it.
 */
export function frameNode(name: string, rects: Rect[], onOpen?: () => void): FrameNode {
  const r = frameAround(rects)
  return {
    id: FRAME, type: 'frame', data: { name, onOpen }, position: { x: r.x, y: r.y }, width: r.width, height: r.height,
    measured: { width: r.width, height: r.height }, style: { pointerEvents: 'none' },
    selectable: false, draggable: false, connectable: false, focusable: false, zIndex: -1,
  }
}

/** The room a fit leaves at the bottom for the flow player's card when it does not know how tall the card is. */
export const PLAYER_ROOM = 200

/**
 * The room a fit leaves at the bottom for the player's strip, docked at the foot of the canvas and `card` tall: the strip and a little air, at least 80, and never more than 60% of the
 * canvas, which is `canvas` tall (a strip taller than that covers some of the diagram).
 */
export const roomForCard = (card: number, canvas: number): number => Math.max(80, Math.min(card + 24, Math.floor(canvas * 0.6)))

/**
 * What fitView is given: room for the details panel (right) and the navigator (left), each as wide as it is or 0 when closed, and for the flow player: true for the usual room, or the pixels
 * its card takes (see roomForCard).
 */
export const fitOptions = (panel: number, player: boolean | number, nav = 0): FitViewOptions => ({
  maxZoom: 1,
  padding: { top: '40px', left: `${nav > 0 ? nav + 40 : 40}px`, right: `${panel > 0 ? panel + 40 : 40}px`, bottom: `${typeof player === 'number' ? player : player ? PLAYER_ROOM : 40}px` },
})

/**
 * Where to move the viewport so `box` shows between the navigator (`nav` wide, 0 when closed) and the details panel, or undefined when
 * it already does. `size` is the canvas. A box wider than the room keeps its left edge in sight.
 */
export function panIntoView(box: Rect, view: Viewport, size: { width: number; height: number }, panel = PANEL, margin = 24, nav = 0): Viewport | undefined {
  const room = size.width - Math.min(panel, size.width)
  const left = box.x * view.zoom + view.x
  const top = box.y * view.zoom + view.y
  const shift = (from: number, to: number, limit: number, start = 0) => Math.max(start + margin - from, Math.min(0, limit - margin - to))
  const dx = shift(left, left + box.width * view.zoom, room, nav)
  const dy = shift(top, top + box.height * view.zoom, size.height)
  return dx === 0 && dy === 0 ? undefined : { ...view, x: view.x + dx, y: view.y + dy }
}

/** Milliseconds a click on a box that opens waits, in case it is the first half of a double-click. */
export const DOUBLE_CLICK = 250
