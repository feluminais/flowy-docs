import { plural } from '../../src/core/text.ts'
import { useMemo, useState } from 'react'
import type { FormEvent, ReactNode } from 'react'
import { typesIn } from '../../src/core/check.ts'
import type { Problem } from '../../src/core/problem.ts'
import type { DataInput } from '../../src/core/data.ts'
import { lineKey } from '../../src/core/failures.ts'
import { kindName, kindOf, lookOf, mergedLook, PLAIN_NAME } from '../../src/core/kinds.ts'
import { MOVE_WORDS } from '../../src/core/lanes.ts'
import { getObject, isExternal, linksOf, pairMode, projectAbout, projectName, ROOT } from '../../src/core/model.ts'
import { parseData } from '../../src/core/data.ts'
import type { Connection, FlowyObject, Group, Link, Model, ObjectType, Step } from '../../src/core/model.ts'
import { encodePath, isRepoPath, isWebAddress } from '../../src/core/paths.ts'
import { ANIMATION_KINDS, animationFields, animationWith, KIND_SKETCHES, NAME_MAX, OUTCOME_SKETCHES, OUTCOMES, outcomeBlock, REASON_MAX } from '../../src/core/animation.ts'
import type { AnimationKey } from '../../src/core/animation.ts'
import { deleteFlow, groupSteps, OpError, putFlow, putGroup, putObject, putPayload, relabel, removeGroup, removeStep, reorderConnections, setCode, setGroupKind, setKind, setLinePayloads, setPairs, setProject, setStepAnimation, setStepGroup, updateFlow } from '../../src/core/ops.ts'
import type { ObjectInput, PayloadInputInline } from '../../src/core/ops.ts'
import type { Target } from '../../src/core/dependents.ts'
import type { StateMark, StateName } from '../../src/core/states.ts'
import { declaredGroups, hasLanes, takesOption } from '../../src/core/structure.ts'
import { computeView, nameOf, parentOf, placeEnds } from '../../src/core/views.ts'
import { Description } from './Box.tsx'
import { CarriedRows, idsOf, NewPayload, PayloadForm, payloadChoices, PayloadRow } from './Payloads.tsx'
import { LineKindPicker, PairsPicker, PayloadPicker } from './Pickers.tsx'
import { connectionPayloads, lineCarries, payloadsOf } from '../../src/core/payloads.ts'
import { CodeFields, CodeSection } from './Code.tsx'
import { LookSwatch } from './kinds.tsx'
import { DataField, DataSection } from './Data.tsx'
import { carriedOn, connectionsOf, linesOf, newId, pickStepState, problemsOf, stateOf, stepStateShapes, withKey } from './edit.ts'
import type { BoxLine } from './edit.ts'
import { StateGlyph, stateClasses, stateWord } from './states.tsx'
import { Field, Panel } from './forms.tsx'
import type { Common, SaveEdit } from './forms.tsx'
import { openInEditor, vscode } from './host.ts'
import { Chip, kindClass, lookVars, ObjectTile, Section, TypeTile } from './Chrome.tsx'
import { ColorPicker, ExternalToggle, IconPicker, KindPicker, OpacityPicker, ShapePicker, SketchPicker, StatePicker, TypePicker } from './Pickers.tsx'
import type { Sketch } from './Pickers.tsx'
import { Alert, ArrowDown, ArrowLeft, ArrowUp, ArrowRight, ArrowsLeftRight, ArrowsSplit, Check, ChevronDown, ChevronRight, Cloud, Code, File, Folder, GitFork, iconOf, Link as LinkIcon, Pencil, Play, Plus, Repeat, Route, Sparkles, Table, Text, Trash, Close } from './icons.tsx'
import { LinkList, linkLine, parseLinks } from './ObjectLinks.tsx'
import { SourceField, SourceList } from './Source.tsx'

/**
 * What Details shows at the top level when nothing is picked: the system's name and what it is (the
 * `name:` and `about:` of model.yaml), how much there is, and where to go next. In edit mode a form for the two.
 */
export function OverviewPanel({ model, totals, editing, run, onClose }: Common & { totals: { shapes: number; flows: number; problems: number }; editing: boolean }) {
  const [name, about] = [projectName(model), projectAbout(model)]
  return (
    <Panel onClose={onClose}>
      <h2>{name || 'Overview'}</h2>
      <p className="muted">{plural(totals.shapes, 'shape')} · {plural(totals.flows, 'flow')}{totals.problems > 0 && ` · ${plural(totals.problems, 'problem')}`}</p>
      {about && !editing && <div className="prose"><Description text={about} /></div>}
      {editing ? (
        <form className="form" onSubmit={e => e.preventDefault()}>
          <Section icon={Pencil} title="Details" />
          <div className="card">
            <Field label="Name" value={name} onSave={value => run(m => setProject(m, { name: value }))} />
          </div>
          <Field label="About (Markdown)" value={about} multiline onSave={value => run(m => setProject(m, { about: value }))} />
          <PairsPicker value={pairMode(model)} onPick={mode => void run(m => setPairs(m, mode))} />
        </form>
      ) : !about && <p className="muted">Click a shape.</p>}
    </Panel>
  )
}

function ProblemList({ problems }: { problems: Problem[] }) {
  return problems.length === 0 ? null : (
    <div className="problem-box">
      <Alert size={16} />
      <ul className="problem-list">{problems.map((p, i) => <li key={i}>{p.message}</li>)}</ul>
    </div>
  )
}

/** The top of a shape's panel: its tile, its name, and chips for its type, its tech, whether it is outside, and what is wrong with it. Tinted in the shape's colour. */
function ObjectHeader({ model, id, object, problems, state }: { model: Model; id: string; object: FlowyObject; problems: number; state?: StateMark }) {
  const external = isExternal(object)
  return (
    <header className={`hero ${kindClass(object.type, external)}`} style={lookVars({ color: object.color })}>
      <ObjectTile model={model} object={object} size={48} />
      <div>
        <h2>{object.name || id}</h2>
        <div className="chips">
          <Chip kind={kindClass(object.type)} icon={iconOf(object.type)}>{object.type || 'shape'}</Chip>
          {object.tech && <Chip icon={Code}>{object.tech}</Chip>}
          {external && <Chip kind="t-external" icon={Cloud}>external</Chip>}
          {problems > 0 && <Chip kind="warn" icon={Alert}>{problems} problem{problems === 1 ? '' : 's'}</Chip>}
        </div>
        {state && <p className={`stateline ${stateClasses(state)}`}><span className="muted">State</span><StateGlyph mark={state} />{stateWord(state)}</p>}
      </div>
    </header>
  )
}


/** The payloads written in place on a connection, kept as they are when the picker changes the ones it names. */
const inlineOf = (c: Connection): PayloadInputInline[] => (Array.isArray(c.payloads) ? c.payloads.filter((r): r is PayloadInputInline => typeof r !== 'string') : [])

/** The model with one connection no longer naming a payload, read from that model so a change made since is kept. */
function withoutPayload(m: Model, which: { from: string; to: string; label: string }, id: string): Model {
  const c = m.connections.find(k => k.from === which.from && k.to === which.to && (k.label ?? '') === which.label)
  return c ? setLinePayloads(m, which, [...idsOf(c.payloads).filter(x => x !== id), ...inlineOf(c)]) : m
}

/** A connection's ends, when they're boxes inside the line's ends rather than the ends themselves. */
const inside = (model: Model, c: Connection, line: BoxLine) =>
  c.from === line.from && c.to === line.to ? undefined : `${nameOf(model, c.from)} → ${nameOf(model, c.to)}`

function CollapsibleSection({ icon: Icon, title, count, defaultOpen = true, children }: {
  icon: typeof Text; title: string; count?: number; defaultOpen?: boolean; children: ReactNode
}) {
  const [open, setOpen] = useState(defaultOpen)
  return (
    <div className="collapsible-section">
      <button type="button" className="source-toggle" aria-expanded={open} onClick={() => setOpen(o => !o)}>
        {open ? <ChevronDown size={13} /> : <ChevronRight size={13} />}
        <Icon size={14} />
        <span className="source-toggle-title">{title}</span>
        {count !== undefined && <span className="count">{count}</span>}
        <span className="source-toggle-rule" aria-hidden="true" />
      </button>
      {open && children}
    </div>
  )
}

/**
 * Every line touching a box, out and in, so the panel shows its connections without clicking each
 * line. A line that stands for several connections opens to list them. The other box's name opens its
 * panel, and pointing at a row lights its line on the canvas.
 */
function LineList({ model, id, onPick, onHover }: { model: Model; id: string; onPick: (id: string) => void; onHover: (line?: string) => void }) {
  // Read once for the shape: the panel draws again on every change elsewhere, and what steps send scans every flow.
  const { out, in: incoming } = useMemo(() => linesOf(model, id), [model, id])
  const extras = useMemo(() => carriedOn(model, id, [...out, ...incoming]), [model, id, out, incoming])
  // Where a project draws a line for each connection, pointing at a connection lights its own line, not the whole pair.
  const drawn = useMemo(() => {
    const strands = pairMode(model) === 'separate' ? computeView(model, parentOf(model, id)).strands : undefined
    return new Map((strands ?? []).flatMap(s => s.connections.map(i => [model.connections[i], s.id] as const)))
  }, [model, id])
  if (out.length + incoming.length === 0) return null
  const view = parentOf(model, id)
  const label = (c: Connection) => c.label || <span className="muted">no label</span>
  // What a connection carries, under its label: the way each goes is the way the connection runs on this line.
  const carried = (c: Connection, line: BoxLine) => {
    const back = placeEnds(model, view, c.from, c.to)?.[0] !== line.from
    return connectionPayloads(model, c).map((p, i) => <PayloadRow key={i} shown={p} back={back} />)
  }
  const row = (line: BoxLine, Arrow: typeof ArrowRight) => {
    const other = getObject(model, line.other)
    const own = line.connections.length === 1 ? drawn.get(line.connections[0]) : undefined
    return (
    <li key={lineKey(line.from, line.to)} className="row" onMouseEnter={() => onHover(own ?? lineKey(line.from, line.to))} onMouseLeave={() => onHover(undefined)}>
      <span className="dirn" aria-hidden="true"><Arrow size={14} /></span>
      <div>
        <div className="other">
          <ObjectTile model={model} object={other} size={22} />
          <button type="button" className="link" onClick={() => onPick(line.other)}>{nameOf(model, line.other)}</button>
        </div>
        {line.connections.length === 1 ? (
          <>
            <div>{label(line.connections[0])}</div>
            {inside(model, line.connections[0], line) && <div className="muted">{inside(model, line.connections[0], line)}</div>}
            {carried(line.connections[0], line)}
          </>
        ) : (
          <details>
            <summary>{line.connections.length} connections</summary>
            <ul>
              {line.connections.map((c, i) => <li key={i} onMouseEnter={() => onHover(drawn.get(c) ?? lineKey(line.from, line.to))}><div>{label(c)}</div><div className="muted">{inside(model, c, line)}</div>{carried(c, line)}</li>)}
            </ul>
          </details>
        )}
        {/* What only flow steps send along the line, once for the line, each saying where it comes from. */}
        <CarriedRows model={model} carried={extras.get(line) ?? []} />
      </div>
    </li>
    )
  }
  return (
    <section className="lines-of" aria-label="Connections">
      {out.length > 0 && <CollapsibleSection icon={ArrowRight} title="Out" count={out.length}><ul>{out.map(l => row(l, ArrowRight))}</ul></CollapsibleSection>}
      {incoming.length > 0 && <CollapsibleSection icon={ArrowLeft} title="In" count={incoming.length}><ul>{incoming.map(l => row(l, ArrowLeft))}</ul></CollapsibleSection>}
    </section>
  )
}

type Lines = { onPick: (id: string) => void; onHover: (line?: string) => void }

/** How a panel deletes: the app looks at what depends on the targets, and either deletes at once or asks (see UsedBy). `then` runs once they are gone. */
export type Delete = (targets: Target[], then?: () => void) => void

/** An object's description, code, links, source and connections, or in edit mode a form for its name, type, tech, description, code, source and links. */
export function ObjectPanel({ model, id, editing, problems, codeBase, state, run, onClose, onPick, onHover, onDelete }: Common & Lines & { onDelete: Delete; id: string; editing: boolean; problems: Problem[]; codeBase?: string; state?: StateMark }) {
  const object = getObject(model, id)
  if (!object) return null
  const save = (fields: Omit<ObjectInput, 'id'>) => run(m => putObject(m, { id, ...fields }))
  const ours = problemsOf(model, problems, id)
  const mine = <ProblemList problems={ours} />
  const header = <ObjectHeader model={model} id={id} object={object} problems={ours.length} state={state} />
  if (!editing) return (
    <Panel onClose={onClose}>
      {header}
      {mine}
      <CollapsibleSection key={`${id}-desc`} icon={Text} title="Description">
        <div className="prose">{object.description ? <Description text={object.description} /> : <p className="muted">No description yet.</p>}</div>
      </CollapsibleSection>
      <DataSection object={object} />
      <CodeSection object={object} />
      <LinkList object={object} />
      <LineList model={model} id={id} onPick={onPick} onHover={onHover} />
      <SourceList key={`${id}-source`} code={object.code} collapsible expanded={false} />
    </Panel>
  )
  // A type the nesting rules don't allow here stays in the list, so the form shows what the file says.
  const types = [...new Set([...typesIn(model, parentOf(model, id)), object.type])].filter(Boolean)
  return (
    <Panel onClose={onClose}>
      {header}
      {mine}
      <form key={id} className="form" onSubmit={e => e.preventDefault()}>
        <Section icon={Pencil} title="Details" />
        <div className="card">
          <Field label="Name" value={object.name ?? ''} onSave={name => save({ name })} />
          <TypePicker types={types} value={object.type} onPick={type => void save({ type })} />
          <ExternalToggle on={isExternal(object)} onToggle={external => void save({ external })} />
          <Field label="Tech" value={object.tech ?? ''} onSave={tech => save({ tech })} />
        </div>
        <Section icon={Sparkles} title="Look" />
        <div className="card">
          <ShapePicker object={object} onPick={shape => void save({ shape })} />
          <ColorPicker object={object} onSave={color => save({ color })} />
          <OpacityPicker object={object} onSave={opacity => save({ opacity })} />
          <IconPicker model={model} object={object} onPick={icon => void save({ icon })} />
        </div>
        <Section icon={Text} title="Description" />
        <Field label="Description (Markdown)" value={object.description ?? ''} multiline onSave={description => save({ description })} />
        {(object.type === 'store' || object.data !== undefined) && (
          <>
            <Section icon={Table} title="Data" />
            <DataField object={object} onSave={text => run(m => putObject(m, { id, data: parseData(text) as DataInput[] }))} />
          </>
        )}
        <Section icon={Code} title="Code" />
        <CodeFields object={object} onSave={snippets => save({ snippets })} />
        <Section icon={Folder} title="Source" />
        <SourceField code={object.code} onSave={code => save({ code })} />
        <Section icon={LinkIcon} title="Links" />
        <Field label="Links (one per line: title | address)" value={linksOf(object).map(linkLine).join('\n')} multiline
          onSave={text => save({ links: parseLinks(text, linksOf(object)) })} />
      </form>
      <LineList model={model} id={id} onPick={onPick} onHover={onHover} />
      <p className="muted">id: {id}</p>
      <button className="danger" onClick={() => onDelete([{ object: id }], onClose)}><Trash size={16} />Delete</button>
    </Panel>
  )
}

/**
 * The connections one line stands for (a zoomed-out line can merge several), each with its label. A view draws one line between two shapes,
 * so when connections run both ways they are listed under one heading per way.
 */
export function LinePanel({ model, view, from, to, strand, editing, problems, run, onClose, onDelete, onHover, onVisualize, focusLabel, announce }: Common & { onDelete: Delete; onHover?: (line?: string) => void; onVisualize?: () => void; view: string; from: string; to: string; strand?: string; editing: boolean; problems: Problem[]; focusLabel?: number; announce?: (text: string) => void }) {
  // A payload made from a name in the picker, until its first About saves it (see NewPayload): which connection, and its name.
  const [fresh, setFresh] = useState<{ index: number; name: string }>()
  const lines = connectionsOf(model, view, from, to)
  // Where a project draws a line for each connection, each connection is a line of its own: the id of the one each card is, to light it on the canvas and to show which one was picked.
  const strands = useMemo(() => {
    const drawn = pairMode(model) === 'separate' ? computeView(model, view).strands : undefined
    return new Map((drawn ?? []).flatMap(s => s.connections.map(i => [i, s.id] as const)))
  }, [model, view])
  if (lines.length === 0) return null
  const ahead = lines.filter(l => !l.back)
  const back = lines.filter(l => l.back)
  const both = ahead.length > 0 && back.length > 0
  // The line as drawn (a shared look shows, a mixed one is plain, see mergedLook), and whether any connection has a kind: only then does each card say what its own is.
  const look = mergedLook(lines.map(l => lookOf(l.connection)), both)
  const kinded = lines.some(l => kindOf(l.connection) !== undefined)
  const separate = strands.size > 0
  /** The lines that run the same way as `l`, in the order of the file, which is the order of the lanes. Move up and Move down swap `l` with its neighbour among them. */
  const group = (l: (typeof lines)[number]) => lines.filter(o => o.back === l.back)
  const move = (l: (typeof lines)[number], by: -1 | 1) => {
    const others = group(l)
    const next = others[others.indexOf(l) + by]
    if (next) void run(m => reorderConnections(m, [l.index], by < 0 ? next.index : next.index + 1))
  }
  const card = (l: (typeof lines)[number], a: string, b: string) => {
    const { index, connection: c } = l
    const which = { from: c.from, to: c.to, label: c.label ?? '' }
    const id = strands.get(index)
    const neighbours = group(l)
    return (
      <section key={index} className={id !== undefined && id === strand ? 'line card current' : 'line card'} aria-current={id !== undefined && id === strand ? 'true' : undefined}
        onMouseEnter={id === undefined ? undefined : () => onHover?.(id)} onMouseLeave={id === undefined ? undefined : () => onHover?.(undefined)}>
        {(c.from !== a || c.to !== b) && <p className="muted">{nameOf(model, c.from)} → {nameOf(model, c.to)}</p>}
        {(kinded || separate) && !editing && <p className="kind-row muted"><LookSwatch look={lookOf(c)} width={44} height={16} />{kindOf(c) === undefined ? PLAIN_NAME : kindName(kindOf(c)!)}</p>}
        {editing && separate && (
          // Never hidden: a connection with no other going its way greys both buttons out and says why on each.
          <div className="move-row">
            <button type="button" disabled={neighbours[0] === l} title={neighbours[0] !== l ? undefined : neighbours.length < 2 ? MOVE_WORDS.alone : MOVE_WORDS.first} onClick={() => move(l, -1)}><ArrowUp size={14} />{MOVE_WORDS.up}</button>
            <button type="button" disabled={neighbours.at(-1) === l} title={neighbours.at(-1) !== l ? undefined : neighbours.length < 2 ? MOVE_WORDS.alone : MOVE_WORDS.last} onClick={() => move(l, 1)}><ArrowDown size={14} />{MOVE_WORDS.down}</button>
          </div>
        )}
        {editing ? (
          <form className="form" onSubmit={e => e.preventDefault()}>
            <Field label="Label" value={c.label ?? ''} autoFocus={index === focusLabel} onSave={label => run(m => relabel(m, which, label))} />
            <LineKindPicker value={kindOf(c)} onPick={kind => void run(m => setKind(m, which, kind))} />
            {/* What it carries: the payloads written in place stay as they are, after the ones picked. */}
            <PayloadPicker label="Payloads" all={payloadChoices(model)} chosen={idsOf(c.payloads)} many
              onSet={next => void run(m => setLinePayloads(m, which, [...next, ...inlineOf(c)]))} onNew={name => setFresh({ index, name })} />
            {fresh?.index === index && (
              <NewPayload name={fresh.name} onSave={async about => {
                const id = newId(fresh.name, Object.keys(payloadsOf(model)), 'payload')
                const done = await run(m => setLinePayloads(putPayload(m, { id, name: fresh.name, about }), which, [...idsOf(c.payloads), id, ...inlineOf(c)]))
                if (done) setFresh(undefined)
                return done
              }} />
            )}
            {idsOf(c.payloads).map(id => <PayloadForm key={id} model={model} id={id} run={run} offLine={m => withoutPayload(m, which, id)} onDelete={announce} />)}
            <SourceField code={c.code} onSave={code => run(m => setCode(m, { line: which }, code))} />
            <button type="button" className="danger" onClick={() => onDelete([{ line: which }])}><Trash size={16} />Delete</button>
          </form>
        ) : (
          <>
            <p>{c.label || <span className="muted">No label</span>}</p>
            <SourceList code={c.code} />
          </>
        )}
        <ProblemList problems={problems.filter(p => p.connection === index)} />
      </section>
    )
  }
  // A line whose connections all run against the way it was given reads the way they run.
  const [a, b] = ahead.length === 0 ? [to, from] : [from, to]
  const carries = lineCarries(model, view, a, b)
  return (
    <Panel onClose={onClose}>
      <header className="hero ends">
        {[a, b].flatMap((end, i) => {
          const o = getObject(model, end)
          const name = (
            <div key={end + i} className="end">
              <ObjectTile model={model} object={o} size={40} />
              <strong>{nameOf(model, end)}</strong>
            </div>
          )
          const arrow = look ? <LookSwatch key="arrow" look={look} width={56} height={22} both={both} /> : both ? <ArrowsLeftRight key="arrow" size={22} /> : <ArrowRight key="arrow" size={22} />
          return i === 0 ? [name, arrow] : [name]
        })}
      </header>
      <h2 className="visually-hidden">{nameOf(model, a)} {both ? '↔' : '→'} {nameOf(model, b)}</h2>
      {onVisualize && (
        <button type="button" className="visualize-btn" onClick={onVisualize}><Route size={15} />Visualize communication</button>
      )}
      {both ? (
        <>
          <Section icon={ArrowRight} title={`${nameOf(model, from)} → ${nameOf(model, to)}`} count={ahead.length} />
          {ahead.map(l => card(l, from, to))}
          <Section icon={ArrowLeft} title={`${nameOf(model, to)} → ${nameOf(model, from)}`} count={back.length} />
          {back.map(l => card(l, to, from))}
        </>
      ) : (
        <>
          <Section icon={Route} title={lines.length === 1 ? 'Connection' : 'Connections'} count={lines.length} />
          {lines.map(l => card(l, a, b))}
        </>
      )}
      {carries.length > 0 && (
        <section aria-label="Payloads">
          <Section icon={Code} title="Payloads" count={carries.length} />
          <CarriedRows model={model} carried={carries} firstOpen />
        </section>
      )}
    </Panel>
  )
}

/** A new object in the current view, with only the types the nesting rules allow there. */
export function AddPanel({ model, view, run, onAdded, onClose }: Common & { view: string; onAdded: (id: string) => void }) {
  const types = typesIn(model, view)
  const [chosen, choose] = useState<string>()
  const type = (chosen && types.includes(chosen as ObjectType) ? chosen : types[0] ?? '') as ObjectType
  const add = async (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault()
    const form = new FormData(e.currentTarget)
    const name = String(form.get('name')).trim()
    if (!name) return
    let id = ''
    const saved = await run(m => {
      id = newId(name, Object.keys(m.objects), type) // from the fresh model, so it never lands on an existing object
      return putObject(m, { id, type, name, in: view === ROOT ? undefined : view })
    })
    if (saved) onAdded(id)
  }
  return (
    <Panel onClose={onClose}>
      <h2 className="iconhead"><span className="badge"><Plus size={14} /></span>Add to {nameOf(model, view)}</h2>
      {types.length === 0 ? <p className="muted">Nothing can go inside {nameOf(model, view)}.</p> : (
        <form className="form" onSubmit={add}>
          <TypePicker types={types} value={type} onPick={choose} />
          <label>Name<input name="name" autoFocus /></label>
          <button className="primary"><Plus size={16} />Add</button>
        </form>
      )}
    </Panel>
  )
}
