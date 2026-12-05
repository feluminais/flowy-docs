import { SHAPE_DEFS } from '../../src/core/look.ts'
import type { Shape } from '../../src/core/look.ts'
import {
  BOX_CLEARANCE,
  BOX_PAD,
  buildOrthoPath,
  CORNER_RADIUS,
  PORT_MARGIN,
  PORT_PITCH,
  routeOrthogonal,
  STUB,
  TRACK_GAP,
} from '../../src/core/ortho.ts'
import type { OrthoBox, OrthoEdge } from '../../src/core/ortho.ts'

type BoxSpec = { id: string; x: number; y: number; width: number; height: number; shape?: Shape }
type SceneSpec = { name: string; boxes: BoxSpec[]; edges: OrthoEdge[] }

const box = (id: string, x: number, y: number, shape?: Shape, width = 200, height = 72): BoxSpec =>
  shape ? { id, x, y, width, height, shape } : { id, x, y, width, height }

const SCENES: SceneSpec[] = [
  {
    name: 'aligned',
    boxes: [box('a', 100, 0), box('b', 100, 200)],
    edges: [{ id: 'a>b', from: 'a', to: 'b' }],
  },
  {
    name: 'hub',
    boxes: [box('hub', 300, 0), box('left', 0, 180), box('mid', 300, 180), box('right', 600, 180)],
    edges: [
      { id: 'r', from: 'hub', to: 'right' },
      { id: 'l', from: 'hub', to: 'left' },
      { id: 'm', from: 'hub', to: 'mid' },
    ],
  },
  {
    name: 'blocker',
    boxes: [box('top', 200, 0), box('blocker', 200, 160), box('bottom', 200, 320)],
    edges: [{ id: 'skip', from: 'top', to: 'bottom' }],
  },
  {
    name: 'corridor',
    boxes: [box('a1', 0, 0), box('a2', 260, 0), box('b1', 120, 180), box('b2', 380, 180)],
    edges: [
      { id: 'e1', from: 'a1', to: 'b2' },
      { id: 'e2', from: 'a2', to: 'b1' },
    ],
  },
  {
    name: 'shaped',
    boxes: [box('d', 0, 0, 'diamond'), box('c', 300, 160, 'cylinder'), box('e', 600, 0, 'ellipse')],
    edges: [
      { id: 'dc', from: 'd', to: 'c' },
      { id: 'ec', from: 'e', to: 'c' },
    ],
  },
  {
    name: 'hub-corridor',
    boxes: [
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
    ],
    edges: [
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
    ],
  },
]

const POLYLINES = [
  [{ x: 0, y: 0 }, { x: 0, y: 100 }],
  [{ x: 0, y: 0 }, { x: 0, y: 50 }, { x: 100, y: 50 }, { x: 100, y: 100 }],
  [{ x: 0, y: 0 }, { x: 0, y: 50 }, { x: 0, y: 100 }, { x: 120, y: 100 }],
]

export function dumpOrtho(): unknown {
  return {
    constants: { PORT_PITCH, PORT_MARGIN, BOX_PAD, STUB, TRACK_GAP, BOX_CLEARANCE, CORNER_RADIUS },
    polylines: POLYLINES.map(pts => ({ input: pts, result: buildOrthoPath(pts) })),
    scenes: SCENES.map(scene => {
      const boxes: OrthoBox[] = scene.boxes.map(b => ({
        id: b.id,
        rect: { x: b.x, y: b.y, width: b.width, height: b.height },
        edge: b.shape ? SHAPE_DEFS[b.shape].edge : [],
      }))
      const routed = routeOrthogonal(boxes, scene.edges)
      return {
        name: scene.name,
        boxes: scene.boxes,
        edges: scene.edges,
        routes: scene.edges.map(e => ({ id: e.id, ...routed.get(e.id)! })),
      }
    }),
  }
}
