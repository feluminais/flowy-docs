import { animationOf, channelLine, outcomeLine } from '../../src/core/animation.ts'
import { laneRows, LEGEND } from '../../src/core/captions.ts'
import type { Caption, LaneRow, Progress } from '../../src/core/captions.ts'
import { codeRefsOf } from '../../src/core/code.ts'
import type { Change } from '../../src/core/flowdiff.ts'
import type { Flow, Model } from '../../src/core/model.ts'
import type { GroupKind, Stop } from '../../src/core/structure.ts'
import { isView, nameOf, stepEnds } from '../../src/core/views.ts'
import { Description } from './Box.tsx'
import { PayloadRow } from './Payloads.tsx'
import { SourceList } from './Source.tsx'
import { stepPayload, stepReply } from '../../src/core/payloads.ts'
import { CHANGE_NAMES, changeOfStop } from './compare.ts'
import type { ChannelKind } from '../../src/core/animation.ts'
import type { StateMark } from '../../src/core/states.ts'
import { Chip } from './Chrome.tsx'
import { useEffect, useRef, useState } from 'react'
import type { MouseEvent as ReactMouseEvent, PointerEvent as ReactPointerEvent } from 'react'
import { SPEEDS } from './clock.ts'
import type { PlayerClock, Speed } from './clock.ts'
import type { ReactNode } from 'react'
import { ArrowLeft, StepBack, StepForward, ArrowsSplit, ChevronDown, ChevronUp, Close, Columns, GitFork, Help, Autoplay, Pause, Play, Repeat, RepeatStep, Route } from './icons.tsx'
import { ChannelKey } from './Channels.tsx'
import { StateKey } from './states.tsx'
import { readPref, usePref, writePref } from './store.ts'
import { PathList } from './LaneList.tsx'

/** The icon of a kind of group, in the chip, the bracket and the mark on the canvas. */
export const KIND_ICON = { repeat: Repeat, branch: GitFork, parallel: ArrowsSplit } as const satisfies Record<GroupKind, unknown>

type Place = [string, string] | null

/** A mouse click leaves no focus on the buttons: Chrome would draw the outline on that button at the next key, and Space is for the player. A press from the keyboard keeps it. */
function letGo(e: ReactMouseEvent<HTMLDivElement>) {
  const button = document.activeElement
  if (e.detail > 0 && button instanceof HTMLElement && e.currentTarget.contains(button)) button.blur()
}

/** Where the legend's open or closed is kept, so it is as last time. Storage may be blocked or empty: the legend then starts closed. */
const LEGEND_KEY = 'flowy.legend'
/** Where it is kept whether the strip shows the step or only its chips and controls. */
const FOLD_KEY = 'flowy.playerFold'

type Props = {
  model: Model
  flow: Flow
  stops: Stop[]
  /** The stop on show. */
  stop: number
  /** Where each step of the flow lands in the view (null where it can't be shown), by file step number. */
  ends: Place[]
  caption: Caption
  progress: Progress
  /** The shapes on the canvas that are in a state at this stop (see marksOf), for the key. */
  marks: Record<string, StateMark>
  /** The kinds of channel open at this stop (see channelsAt), for the key. */
  channels: ChannelKind[]
  /** Whether the button says Pause (Play is on, or the step you took still moves) or Play. */
  showsPause: boolean
  moving: boolean
  /** Whether a step that moves plays again after a rest. */
  repeat: boolean
  autoplay: boolean
  /** The flow the reader came from and the step they left it at, when they opened this one from it. */
  trail?: { name: string; step: number }
  /** What differs from the other flow of a comparison, by file step number: the bar's cell for a step takes the mark's colour. */
  changes?: Record<number, Change>
  /** The player's time: the cell of the stop on show fills as far as its motion has got. */
  clock: PlayerClock
  speed: Speed
  onSpeed: (speed: Speed) => void
  /** Dragging the bar while paused (see usePlayback): go to a stop and a fraction of the way through it. */
  scrub: Scrub
  onStep: (stop: number) => void
  onPlay: () => void
  onAutoplay: () => void
  onReplay: () => void
  onRepeat: () => void
  /** Compare with another flow: `off` is why the button is greyed out, `picker` the popover `open` shows above the card. Without it there is no Compare button (a pane of a comparison has none). */
  compare?: { off?: string; open: boolean; onToggle: () => void; picker: ReactNode }
  /** Stop, open a linked flow and go back to the one it was opened from. A pane of a comparison has none of them: its Stop and Open flow are greyed out, as it never leaves its flow. */
  onStop?: () => void
  onOpenFlow?: (id: string) => void
  onBack?: () => void
  /** The room the panels take at the canvas's sides, in pixels: the strip spans the canvas between them. */
  inset?: { left: number; right: number }
}

type Scrub = (stop: number, fraction: number) => void

const IN_A_PANE = 'Not while comparing'
const STILL = 'Nothing moves on this step'
/** How soon a second click of Back goes to the step before, in ms. */
const BACK_AGAIN = 2000

/** What Back does on this stop: a step that moves plays again first. */
const backTip = (stop: number, moving: boolean): string | undefined =>
  !moving ? (stop === 0 ? STILL : undefined) : stop === 0 ? 'Replay the step' : 'Replay the step, twice for the one before'

/**
 * The cell under the pointer, or the nearest one (a cell is four pixels high, so a drag strays off it), and how far along it the pointer is. A branch draws
 * the cells of one lane, so a drag goes along that lane; the lane list reaches the others.
 */
function cellAt(bar: HTMLElement, x: number, y: number): { stop: number; fraction: number } | undefined {
  let best: { stop: number; fraction: number; score: number } | undefined
  for (const cell of bar.querySelectorAll<HTMLElement>('.cell[data-stop]')) {
    const r = cell.getBoundingClientRect()
    const dx = Math.max(r.left - x, 0, x - r.right)
    const dy = Math.max(r.top - y, 0, y - r.bottom)
    const score = dx * 4 + dy
    if (best === undefined || score < best.score) best = { stop: Number(cell.dataset.stop), fraction: r.width > 0 ? Math.min(1, Math.max(0, (x - r.left) / r.width)) : 0, score }
  }
  return best && { stop: best.stop, fraction: best.fraction }
}

/** Keeps the cell of the stop on show filled as far as the clock has got through its motion: written straight to the cell on each frame, not through React. */
function useFill(bar: React.RefObject<HTMLDivElement | null>, clock: PlayerClock, stop: number) {
  useEffect(() => {
    let frame = 0
    const draw = () => {
      const cell = bar.current?.querySelector<HTMLElement>('.cell.now')
      const length = clock.length
      cell?.style.setProperty('--fill', String(length > 0 ? Math.min(1, clock.elapsed() / length) : 1))
      frame = !clock.paused && length > 0 && clock.elapsed() < length ? requestAnimationFrame(draw) : 0 // a motion that says how long it is wakes it
    }
    draw()
    const heard = clock.subscribe(() => {
      if (frame === 0) frame = requestAnimationFrame(draw)
    })
    return () => {
      heard()
      cancelAnimationFrame(frame)
    }
  }, [clock, stop])
}

/** What a branch's box says: which flow path is on show, how many flow paths outside it, or "Only if" for a branch of one path. */
const branchWords = (rows: LaneRow[]): string => {
  const on = rows.findIndex(r => r.state === 'on')
  return rows.length <= 1 ? 'Only if' : on >= 0 ? `Path ${on + 1} of ${rows.length}` : `${rows.length} paths`
}

const DEFAULT_HEIGHT = 230
const MIN_BODY_HEIGHT = 56
/** Where the height the player was dragged to is kept. Double-clicking its edge forgets it. */
const HEIGHT_KEY = 'flowy.playerHeight'
const savedHeight = (): number | null => {
  const height = Number(readPref(HEIGHT_KEY))
  return Number.isFinite(height) && height > 0 ? height : null
}

function minPlayerHeight(narrow: boolean): number {
  const chrome = narrow ? 124 : 96
  return chrome + MIN_BODY_HEIGHT
}

/** Short hover hint for a stop in the progress bar: step number, endpoints and summary text. */
function stepHint(model: Model, flow: Flow, stop: Stop, index: number, ends: Place[]): string {
  if (stop.steps.length === 1) {
    const i = stop.steps[0]
    const step = flow.steps[i]
    const pair = step.from === undefined ? '' : stepEnds(model, step, ends[i])
    const head = pair !== '' ? `Step ${index + 1}: ${pair}` : `Step ${index + 1}`
    const text = (step.text ?? '').trim()
    return text !== '' ? `${head}\n${text}` : head
  }
  const lines = [`Step ${index + 1}`]
  for (const i of stop.steps) {
    const step = flow.steps[i]
    const pair = step.from === undefined ? '' : stepEnds(model, step, ends[i])
    const text = (step.text ?? '').trim()
    const line = pair !== '' && text !== '' ? `${pair}: ${text}` : pair || text
    if (line !== '') lines.push(line)
  }
  return lines.join('\n')
}

/**
 * How far a flow has got: a cell for each stop, filled up to the stop shown. A repeat or parallel group is boxed, with the line that says
 * what it is at the foot of the box, and a box with an `until` is dashed (it may stop before its last time). A branch with multiple paths
 * puts a clickable path selector right under its cells. In a comparison, a cell takes the colour of what differs at its stop (`changes`, by file step number).
 */
function Bar({ model, flow, ends, progress, now, stops, changes, clock, scrub, onStep, onReplay, openBranch, onToggleBranch }: {
  model: Model; flow: Flow; ends: Place[]; progress: Progress; now: number; stops: Stop[]; changes?: Record<number, Change>; clock: PlayerClock; scrub: Scrub
  onStep: (stop: number) => void; onReplay: () => void; openBranch: number | null; onToggleBranch: (group: number, anchor: HTMLElement) => void
}) {
  const bar = useRef<HTMLDivElement>(null)
  useFill(bar, clock, now)
  const dragging = useRef(false)
  const [hovered, setHovered] = useState<{ stop: number; text: string; left: number } | null>(null)
  const seekTo = (e: ReactPointerEvent<HTMLDivElement>) => {
    const at = cellAt(e.currentTarget, e.clientX, e.clientY)
    if (at) scrub(at.stop, at.fraction)
  }
  const press = (e: ReactPointerEvent<HTMLDivElement>) => {
    if (e.button !== 0) return
    const at = cellAt(e.currentTarget, e.clientX, e.clientY)
    if (clock.paused) {
      e.currentTarget.setPointerCapture(e.pointerId)
      dragging.current = true
      if (at) scrub(at.stop, at.fraction)
    } else if (at) {
      if (at.stop === now) onReplay()
      else onStep(at.stop)
    }
  }
  const move = (e: ReactPointerEvent<HTMLDivElement>) => {
    if (dragging.current) seekTo(e)
  }
  const release = () => {
    dragging.current = false
  }
  const here = progress.cells.find(c => c.stop === now)
  // The cells by where they go, read once: looking each column up in every cell would cost the square of the steps, at every step of a long flow.
  const groupAt = new Map<number, number>()
  const plainAt = new Map<number, Progress['cells']>()
  const inGroup = new Map<number, Progress['cells']>()
  const add = (map: Map<number, Progress['cells']>, key: number, c: Progress['cells'][number]) => {
    const list = map.get(key)
    if (list) list.push(c)
    else map.set(key, [c])
  }
  for (const c of progress.cells) {
    if (c.group < 0) add(plainAt, c.col, c)
    else {
      if (c.row === 0 && !groupAt.has(c.col)) groupAt.set(c.col, c.group)
      add(inGroup, c.group, c)
    }
  }
  const parts: ({ at: number; plain: true } | { at: number; plain: false; group: number })[] = []
  for (let col = 0; col < progress.cols;) {
    const group = groupAt.get(col) ?? -1
    if (group < 0) {
      parts.push({ at: col, plain: true })
      col++
    } else {
      parts.push({ at: col, plain: false, group })
      col = progress.brackets[group].to + 1
    }
  }
  const cell = (c: Progress['cells'][number], row: number) => {
    const className = ['cell', c.stop < now ? 'done' : '', c.stop === now ? 'now' : ''].filter(Boolean).join(' ')
    const change = changes && changeOfStop(stops[c.stop]?.steps ?? [], changes)
    const hint = c.stop >= 0 && c.stop < stops.length ? stepHint(model, flow, stops[c.stop], c.stop, ends) : ''
    const meta = [c.title, change && CHANGE_NAMES[change]].filter(Boolean).join(', ')
    const text = [hint, meta].filter(Boolean).join('\n')
    const enter = (e: ReactPointerEvent<HTMLSpanElement>) => {
      if (!text || !bar.current) return
      const br = bar.current.getBoundingClientRect()
      const cr = e.currentTarget.getBoundingClientRect()
      setHovered({ stop: c.stop, text, left: cr.left - br.left + cr.width / 2 })
    }
    const leave = () => setHovered(cur => cur?.stop === c.stop ? null : cur)
    return <span key={c.stop} data-stop={c.stop} data-change={change} className={className} style={{ gridColumn: c.col - (c.group >= 0 ? progress.brackets[c.group].from : c.col) + 1, gridRow: row }} onPointerEnter={enter} onPointerLeave={leave} />
  }
  return (
    <div ref={bar} className="progress" role="slider" tabIndex={0} aria-label="Step" aria-valuemin={1} aria-valuemax={stops.length} aria-valuenow={now + 1}
      aria-valuetext={`Step ${now + 1} of ${stops.length}`} onPointerDown={press} onPointerMove={move} onPointerUp={release} onPointerCancel={release} onLostPointerCapture={release} onPointerLeave={() => setHovered(null)}>
      {hovered && <div className="step-hint" role="tooltip" style={{ left: hovered.left }}>{hovered.text}</div>}
      {parts.map((part, i) => {
        if (part.plain) return <div key={part.at} className="stretch" style={{ flex: 1 }}>{(plainAt.get(part.at) ?? []).map(c => cell(c, 1))}</div>
        const b = progress.brackets[part.group]
        const span = b.to - b.from + 1
        const mine = inGroup.get(part.group) ?? []
        if (b.kind === 'branch') {
          // One box, however many flow paths: the cells of the path on show (or first outside the branch), and a clickable path selector under it.
          const rows = laneRows(progress, part.group, now)
          const row = here?.group === part.group ? here.row : 0
          const shown = mine.filter(c => c.row === row)
          const multi = rows.length > 1
          return (
            <div key={part.at} className={`stretch grp branch${!multi ? ' maybe' : ''}`} style={{ flex: span }} title={multi ? undefined : b.title}>
              <div className="runs" style={{ gridTemplateColumns: `repeat(${span}, 1fr)`, gridTemplateRows: '4px' }}>{shown.map(c => cell(c, 1))}</div>
              {multi ? (
                <button type="button" className="bracket branch-pick" aria-haspopup="listbox" aria-expanded={openBranch === part.group} aria-label="Flow paths" title="Choose flow path"
                  onPointerDown={e => e.stopPropagation()}
                  onClick={e => {
                    e.stopPropagation()
                    onToggleBranch(part.group, e.currentTarget)
                  }}>
                  <GitFork size={13} /><span>{branchWords(rows)}</span><ChevronUp size={12} />
                </button>
              ) : (
                <span className="bracket">
                  <GitFork size={11} /><span>{branchWords(rows)}</span>
                </span>
              )}
            </div>
          )
        }
        const Icon = KIND_ICON[b.kind]
        return (
          <div key={part.at} className={`stretch grp ${b.kind}${b.maybe ? ' maybe' : ''}`} style={{ flex: span }} title={b.title}>
            <div className="runs" style={{ gridTemplateColumns: `repeat(${span}, 1fr)`, gridTemplateRows: '4px' }}>{mine.map(c => cell(c, 1))}</div>
            <span className="bracket"><Icon size={11} /><span>{b.text}</span></span>
          </div>
        )
      })}
    </div>
  )
}

/** The chips over the card's body: the flow, the step and the group it is in, then Compare and the legend's button. */
function Chips({ flow, stop, count, caption, kind, progress, compare, legend, grouped, onLegend, fold }: {
  flow: Flow; stop: number; count: number; caption: Caption; kind: GroupKind | undefined; progress: Progress; compare?: Props['compare']; legend: boolean; grouped: boolean; onLegend: () => void
  fold: { folded: boolean; onFold: () => void }
}) {
  const GroupIcon = kind === undefined ? undefined : KIND_ICON[kind]
  const group = kind === 'branch' ? progress.cells.find(c => c.stop === stop)?.group ?? -1 : -1
  const branchName = group >= 0 ? (laneRows(progress, group, stop).find(r => r.state === 'on')?.name ?? '') : ''
  const chipText = group >= 0 ? (branchName || caption.chip) : caption.chip
  return (
    <div className="chips">
      <Chip icon={Play}>{flow.name}</Chip>
      <Chip kind="accent">Step {stop + 1} of {count}</Chip>
      {chipText !== '' && <Chip icon={GroupIcon}>{chipText}</Chip>}
      {compare && (
        <button className="compare-btn" data-compare-toggle aria-pressed={compare.open} disabled={compare.off !== undefined} title={compare.off ?? 'Compare with another flow (C)'} onClick={compare.onToggle}><Columns size={14} />Compare</button>
      )}
      {grouped && (
        <button className="help" aria-label="Key" title="Key" aria-pressed={legend} onClick={onLegend}><Help size={15} /></button>
      )}
      <button className="fold" aria-label={fold.folded ? 'Show the step' : 'Hide the step'} title={fold.folded ? 'Show the step' : 'Hide the step'} onClick={fold.onFold}>
        {fold.folded ? <ChevronUp size={16} /> : <ChevronDown size={16} />}
      </button>
    </div>
  )
}

type BodyProps = Pick<Props, 'model' | 'flow' | 'stops' | 'stop' | 'ends' | 'caption' | 'progress' | 'marks' | 'channels' | 'onOpenFlow'> & {
  legend: boolean; grouped: boolean; hasFlowSource: boolean; flowSourceOpen: boolean; onToggleFlowSource: (open: boolean) => void
}

/** What the strip shows of one stop between its chips and its controls: optional legend, story on the left, and Details + Flow source on the right. */
function StopBody({ model, flow, stops, stop, ends, caption, marks, channels, legend, grouped, onOpenFlow, hasFlowSource, flowSourceOpen, onToggleFlowSource }: BodyProps) {
  const here = stops[stop]
  const stepDetails = here.steps.map((i, n) => {
    const step = flow.steps[i]
    const sends = stepPayload(model, step)
    const answer = stepReply(model, step)
    const hasCode = codeRefsOf(step.code).length > 0
    const hasAny = Boolean(sends || answer || step.description || hasCode)
    return { i, n, step, sends, answer, hasCode, hasAny }
  }).filter(d => d.hasAny)
  const hasReference = stepDetails.length > 0 || hasFlowSource
  const story = (
    <div className="player-story">
      {caption.text !== '' && <p className="group-text">{caption.text}</p>}
      <StateKey marks={marks} />
      <ChannelKey kinds={channels} />
      {here.steps.map((i, n) => {
        const step = flow.steps[i]
        const link = typeof step.flow === 'string' && step.flow.trim() !== '' ? step.flow.trim() : undefined
        const target = link !== undefined && Object.hasOwn(model.flows, link) ? model.flows[link] : undefined
        const animation = animationOf(step)
        const ended = animation && outcomeLine(animation, id => nameOf(model, id))
        // What a step leaves open or closes is not a failure, so it is told in the accent colour, not the outcome's red.
        const channel = animation && ended === undefined ? channelLine(animation) : undefined
        const outcome = ended ?? channel
        return (
          <div key={i} className={here.steps.length > 1 ? 'lane-block' : undefined}>
            {caption.lanes[n] && <p className="lane-name">{caption.lanes[n]}</p>}
            <p className="player-ends">{stepEnds(model, step, ends[i])}</p>
            <p>{step.text}</p>
            {outcome !== undefined && <p className={channel === undefined ? 'player-outcome' : 'player-outcome channel'}>{outcome}</p>}
            {target && (
              <div className="player-buttons flow-link">
                <button disabled={onOpenFlow === undefined || target.steps.length === 0 || !isView(model, target.view)} title={onOpenFlow === undefined ? IN_A_PANE : undefined} onClick={() => onOpenFlow?.(link!)}><Route size={16} />Open flow: {target.name || link}</button>
              </div>
            )}
          </div>
        )
      })}
    </div>
  )
  const reference = hasReference ? (
    <div className="player-ref">
      {stepDetails.length > 0 && (
        <div className="player-details">
          <div className="player-ref-head">Details</div>
          {stepDetails.map(({ i, n, step, sends, answer }) => (
            <div key={i} className="player-detail-item">
              {here.steps.length > 1 && caption.lanes[n] && <p className="lane-name">{caption.lanes[n]}</p>}
              {sends && <PayloadRow key={`${stop}-${i}-sends`} shown={sends} />}
              {answer && <PayloadRow key={`${stop}-${i}-reply`} shown={answer} back />}
              {step.description && (
                <details key={`${stop}-${i}`} className="more">
                  <summary>More</summary>
                  <Description text={String(step.description)} />
                </details>
              )}
              <SourceList code={step.code} title="Step source" bare inCard />
            </div>
          ))}
        </div>
      )}
      {hasFlowSource && <SourceList code={flow.code} title="Flow source" inCard collapsible expanded={flowSourceOpen} onToggle={onToggleFlowSource} />}
    </div>
  ) : null
  return (
    <>
      {grouped && legend && (
        <dl className="legend">
          {LEGEND.map(row => {
            const Icon = row.kind === null ? undefined : KIND_ICON[row.kind]
            return (
              <div key={row.title}>
                <dt>{Icon && <Icon size={13} />}{row.title}</dt>
                <dd>{row.text}</dd>
              </div>
            )
          })}
        </dl>
      )}
      {reference ? <div className="player-columns">{story}{reference}</div> : story}
    </>
  )
}

/**
 * The flow player: a strip docked at the foot of the canvas, as wide as the room between the panels. Its chips say where you are and the group you are in; under them what
 * happens at this stop (scrollable when resized down), a collapsible Flow source, and one line of controls with the bar. Opens at a steady default height and can be resized by dragging its top edge.
 */
export function Player({ model, flow, stops, stop, ends, caption, progress, marks, channels, showsPause, moving, repeat, autoplay, trail, changes, compare, clock, speed, onSpeed, scrub, onStep, onPlay, onReplay, onRepeat, onAutoplay, onStop, onOpenFlow, onBack, inset }: Props) {
  const here = stops[stop]
  const [legendPref, setLegendPref] = usePref(LEGEND_KEY, 'closed')
  const legend = legendPref === 'open'
  const grouped = progress.brackets.length > 0 // the legend explains groups, so a flow with none has no button
  const toggleLegend = () => setLegendPref(legend ? 'closed' : 'open')
  const [foldPref, setFoldPref] = usePref(FOLD_KEY, 'open')
  const folded = foldPref === 'folded'
  const fold = { folded, onFold: () => setFoldPref(folded ? 'open' : 'folded') }
  const body = useRef<HTMLDivElement>(null)
  const section = useRef<HTMLElement>(null)
  const [userHeight, setUserHeight] = useState(savedHeight)
  const [flowSourceOpen, setFlowSourceOpen] = useState(true)
  const [openBranch, setOpenBranch] = useState<{ group: number; anchor: HTMLElement } | null>(null)
  const [resizing, setResizing] = useState(false)
  // Reset per-flow UI state when opening another flow (keeping the reader's dragged height across flows).
  useEffect(() => {
    setFlowSourceOpen(true)
    setOpenBranch(null)
  }, [flow])
  const hasFlowSource = codeRefsOf(flow.code).length > 0
  const narrow = (section.current?.clientWidth ?? 800) < 560
  const minHeight = minPlayerHeight(narrow)
  const resizeStart = useRef<{ y: number; height: number; now?: number } | null>(null)
  const startResize = (e: ReactPointerEvent<HTMLDivElement>) => {
    if (e.button !== 0 || !section.current) return
    e.currentTarget.setPointerCapture(e.pointerId)
    resizeStart.current = { y: e.clientY, height: section.current.getBoundingClientRect().height }
    setResizing(true)
  }
  const moveResize = (e: ReactPointerEvent<HTMLDivElement>) => {
    if (!resizeStart.current || !section.current) return
    const parentH = section.current.parentElement?.clientHeight ?? 800
    const maxH = Math.max(minHeight, parentH - 48)
    const next = Math.min(maxH, Math.max(minHeight, resizeStart.current.height - (e.clientY - resizeStart.current.y)))
    resizeStart.current.now = next
    setUserHeight(next)
  }
  const endResize = () => {
    if (resizeStart.current?.now !== undefined) writePref(HEIGHT_KEY, String(Math.round(resizeStart.current.now)))
    resizeStart.current = null
    setResizing(false)
  }
  const resetHeight = () => {
    writePref(HEIGHT_KEY, undefined)
    setUserHeight(null)
  }
  // Back plays the step again, and a second click soon after goes to the step before; on a step that doesn't move it goes there at once.
  const lastBack = useRef(-Infinity)
  const back = () => {
    const again = performance.now() - lastBack.current < BACK_AGAIN
    lastBack.current = performance.now()
    if (moving && (!again || stop === 0)) onReplay()
    else onStep(stop - 1)
  }
  const shared = { model, flow, stops, ends, progress, legend, grouped, onOpenFlow }
  const heightStyle = folded
    ? {}
    : userHeight !== null
      ? { height: Math.max(userHeight, minHeight), minHeight }
      : { minHeight: Math.max(DEFAULT_HEIGHT, minHeight) }
  const branchRows = openBranch !== null && openBranch.group < progress.brackets.length && progress.brackets[openBranch.group].kind === 'branch'
    ? laneRows(progress, openBranch.group, stop)
    : null
  return (
    <section className="player" aria-live="polite" ref={section} style={{ ...(inset && { left: inset.left, right: inset.right }), ...heightStyle }}>
      {!folded && (
        <div className={`player-sash${resizing ? ' drag' : ''}`} role="separator" aria-orientation="horizontal" aria-label="Resize flow player" title="Drag to resize, double-click to reset"
          onPointerDown={startResize} onPointerMove={moveResize} onPointerUp={endResize} onPointerCancel={endResize} onDoubleClick={resetHeight} />
      )}
      {trail && onBack && <button className="trail" onClick={onBack}><ArrowLeft size={14} />Back to “{trail.name}”, step {trail.step}</button>}
      <Chips flow={flow} stop={stop} count={stops.length} caption={caption} kind={here.kind} progress={progress} compare={compare} legend={legend} grouped={grouped} onLegend={toggleLegend} fold={fold} />
      {!folded && (
        <div className="player-body" ref={body}>
          <div className="player-stop">
            <StopBody {...shared} stop={stop} caption={caption} marks={marks} channels={channels} hasFlowSource={hasFlowSource} flowSourceOpen={flowSourceOpen} onToggleFlowSource={setFlowSourceOpen} />
          </div>
        </div>
      )}
      {/* One line: the steps, the bar, then how it plays. A narrow strip puts the bar on a line of its own above the buttons, and keeps their words for a screen reader. */}
      <div className="player-buttons player-controls" onClick={letGo}>
        <button disabled={stop === 0 && !moving} title={backTip(stop, moving)} onClick={back}><StepBack size={16} /><span className="word">Back</span></button>
        {/* Play and Pause are one button as wide as its longer word, and Repeat stays greyed out on a step that doesn't move, so the row never reflows. */}
        <button onClick={onPlay} title={showsPause ? 'Pause (Space)' : 'Play (Space)'}>
          {showsPause ? <Pause size={16} /> : <Play size={16} />}
          <span className="same-width"><span className={showsPause ? undefined : 'ghost'} aria-hidden={!showsPause}>Pause</span><span className={showsPause ? 'ghost' : undefined} aria-hidden={showsPause}>Play</span></span>
        </button>
        <button disabled={stop === stops.length - 1} onClick={() => onStep(stop + 1)}><StepForward size={16} /><span className="word">Next</span></button>
        <Bar model={model} flow={flow} ends={ends} progress={progress} now={stop} stops={stops} changes={changes} clock={clock} scrub={scrub} onStep={onStep} onReplay={onReplay} openBranch={openBranch?.group ?? null} onToggleBranch={(g, anchor) => setOpenBranch(cur => cur?.group === g ? null : { group: g, anchor })} />
        <button aria-label="Autoplay" aria-pressed={autoplay} title="Autoplay (A)" onClick={onAutoplay}><Autoplay size={16} /></button>
        <button aria-label="Repeat" aria-pressed={repeat} disabled={!moving || autoplay} title={!moving ? STILL : autoplay ? 'Autoplay is on' : repeat ? 'Repeating: plays again after a rest' : 'Repeat: play again after a rest'} onClick={onRepeat}><RepeatStep size={16} /></button>
        <div className="speed" role="group" aria-label="Speed" title="Speed (S)">
          {SPEEDS.map(s => <button key={s} aria-pressed={speed === s} onClick={() => onSpeed(s)}>{s}×</button>)}
        </div>
        <button disabled={onStop === undefined} title={onStop === undefined ? 'Close the comparison to stop' : undefined} onClick={onStop}><Close size={16} /><span className="word">Stop</span></button>
      </div>
      {compare?.open && compare.picker}
      {branchRows && openBranch && <PathList rows={branchRows} anchor={openBranch.anchor} onPick={onStep} onClose={() => setOpenBranch(null)} />}
    </section>
  )
}
