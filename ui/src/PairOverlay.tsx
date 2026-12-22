import { useEffect, useRef } from 'react'
import { HEAD_PATH, headMatrix } from '../../src/core/heads.ts'
import { DASHES, KIND_IDS, KINDS, kindName, kindOf, lookOf } from '../../src/core/kinds.ts'
import type { KindId, LineLook } from '../../src/core/kinds.ts'
import { getObject } from '../../src/core/model.ts'
import type { Model } from '../../src/core/model.ts'
import { payloadsOf } from '../../src/core/payloads.ts'
import { nameOf } from '../../src/core/views.ts'
import { ObjectTile } from './Chrome.tsx'
import { connectionsOf } from './edit.ts'
import { trapTab, useFocusBack } from './focusback.ts'
import { Close } from './icons.tsx'
import { marksOf } from './kindkey.ts'
import { LookSwatch, MarkPath } from './kinds.tsx'
import { KeyItem, KeyRow } from './legend.tsx'
import { idsOf } from './Payloads.tsx'

/** A full-width arrow spanning between the two ends of a pair, pointing left-to-right or right-to-left (`reverse`), in its kind's colour and marks. */
function PairArrow({ look, kind, reverse }: { look: LineLook; kind: KindId | undefined; reverse: boolean }) {
  const width = 320
  const height = 20
  const [x0, x1, y] = [6, width - 6, height / 2]
  const [startX, endX, dir] = reverse ? [x1, x0, -1] : [x0, x1, 1]
  const dash = DASHES[look.pattern]
  const { head, tail } = marksOf(look, false)
  const cls = ['pair-arrow', kind && `kind-${kind}`].filter(Boolean).join(' ')
  return (
    <svg className={cls} viewBox={`0 0 ${width} ${height}`} aria-hidden="true">
      <line className="look-line" x1={startX} y1={y} x2={endX} y2={y} strokeDasharray={dash.length === 0 ? undefined : dash.join(' ')} />
      {tail && <MarkPath shape={tail} at={{ x: startX, y }} dir={{ x: -dir, y: 0 }} />}
      {head === 'filled'
        ? <path className="kmark fill" d={HEAD_PATH} transform={`matrix(${headMatrix({ x: endX, y }, { x: dir, y: 0 }).join(' ')})`} />
        : <MarkPath shape={head} at={{ x: endX, y }} dir={{ x: dir, y: 0 }} />}
    </svg>
  )
}

/** Focused overlay showing every connection between two shapes side by side with full communication pattern colours, marks, labels and payloads. */
export function PairOverlay({ model, view, from, to, onClose }: { model: Model; view: string; from: string; to: string; onClose: () => void }) {
  const card = useRef<HTMLDivElement>(null)
  const closeBtn = useRef<HTMLButtonElement>(null)
  useFocusBack()
  useEffect(() => { closeBtn.current?.focus({ preventScroll: true }) }, [])

  const lines = connectionsOf(model, view, from, to)
  const ahead = lines.filter(l => !l.back)
  // If every connection runs the other way, put the sender on the left.
  const [leftId, rightId, flip] = ahead.length === 0 ? [to, from, true] : [from, to, false]
  const leftObj = getObject(model, leftId)
  const rightObj = getObject(model, rightId)
  const allPayloads = payloadsOf(model)
  const kindsPresent = KIND_IDS.filter(id => lines.some(l => kindOf(l.connection) === id))

  return (
    <div
      className="pair-backdrop"
      role="dialog"
      aria-modal="true"
      aria-label={`Communication between ${nameOf(model, leftId)} and ${nameOf(model, rightId)}`}
      onMouseDown={e => { if (e.target === e.currentTarget) onClose() }}
      onKeyDown={e => {
        if (e.key === 'Escape') {
          e.stopPropagation()
          onClose()
        } else if (e.key === 'Tab' && card.current) {
          trapTab(e, card.current)
        }
      }}
    >
      <div className="pair-card" ref={card}>
        <header className="pair-head">
          <h2>{nameOf(model, leftId)} and {nameOf(model, rightId)}</h2>
          <button ref={closeBtn} type="button" className="icon" aria-label="Close" title="Close (Esc)" onClick={onClose}><Close size={16} /></button>
        </header>
        <div className="pair-body">
          <div className="pair-end">
            <ObjectTile model={model} object={leftObj} size={40} />
            <strong>{nameOf(model, leftId)}</strong>
            {leftObj?.tech && <span className="pair-meta">{leftObj.tech}</span>}
          </div>
          <div className="pair-lanes">
            {lines.map(({ index, connection: c, back }) => {
              const kind = kindOf(c)
              const reverse = flip ? !back : back
              const [endA, endB] = reverse ? [rightId, leftId] : [leftId, rightId]
              const payloads = idsOf(c.payloads).map(id => allPayloads[id]?.name ?? id)
              return (
                <div key={index} className="pair-row">
                  <div className="pair-row-top">
                    <span className="pair-row-label">{c.label || <span className="muted">No label</span>}</span>
                    {kind && <span className="pair-row-kind">{kindName(kind)}</span>}
                  </div>
                  <PairArrow look={lookOf(c)} kind={kind} reverse={reverse} />
                  {(c.from !== endA || c.to !== endB) && (
                    <span className="pair-row-sub">{nameOf(model, c.from)} → {nameOf(model, c.to)}</span>
                  )}
                  {payloads.length > 0 && (
                    <span className="pair-row-sub">Payloads: {payloads.join(', ')}</span>
                  )}
                </div>
              )
            })}
          </div>
          <div className="pair-end">
            <ObjectTile model={model} object={rightObj} size={40} />
            <strong>{nameOf(model, rightId)}</strong>
            {rightObj?.tech && <span className="pair-meta">{rightObj.tech}</span>}
          </div>
        </div>
        {kindsPresent.length > 0 && (
          <footer className="pair-foot">
            <KeyRow>
              {kindsPresent.map(id => <KeyItem key={id} swatch={<LookSwatch look={KINDS[id].look} kind={id} />}>{KINDS[id].name}</KeyItem>)}
            </KeyRow>
          </footer>
        )}
      </div>
    </div>
  )
}
