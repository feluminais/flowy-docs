import { useEffect, useRef, useState } from 'react'
import type { KeyboardEvent as ReactKeyboardEvent } from 'react'
import type { LaneRow } from '../../src/core/captions.ts'
import { ChevronUp, GitFork } from './icons.tsx'

/** "1 step", "2 steps". */
const stepsWord = (n: number) => (n === 1 ? '1 step' : `${n} steps`)

/**
 * The chip of a stop in a branch: the lane on show, which of how many it is, and a list of every lane it opens above the player. A lane's dot is filled once it has
 * played and half for the lane on show. Picking a lane goes to its first stop (`onPick`); Esc or a press elsewhere closes the list.
 */
export function LaneChip({ rows, onPick }: { rows: LaneRow[]; onPick: (stop: number) => void }) {
  const [open, setOpen] = useState(false)
  const on = Math.max(0, rows.findIndex(r => r.state === 'on'))
  const chip = useRef<HTMLButtonElement>(null)
  const list = useRef<HTMLUListElement>(null)
  useEffect(() => {
    if (!open) return
    // Esc is the list's while it is open, ahead of the player's keys.
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return
      e.stopPropagation()
      setOpen(false)
      chip.current?.focus()
    }
    const onDown = (e: PointerEvent) => {
      if (e.target instanceof Node && !list.current?.contains(e.target) && !chip.current?.contains(e.target)) setOpen(false)
    }
    window.addEventListener('keydown', onKey, true)
    window.addEventListener('pointerdown', onDown, true)
    list.current?.querySelector<HTMLElement>('[aria-selected="true"]')?.focus()
    return () => {
      window.removeEventListener('keydown', onKey, true)
      window.removeEventListener('pointerdown', onDown, true)
    }
  }, [open])
  const pick = (r: LaneRow) => {
    setOpen(false)
    chip.current?.focus()
    if (r.first >= 0) onPick(r.first)
  }
  // The arrow keys move between the lanes.
  const onListKey = (e: ReactKeyboardEvent) => {
    if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return
    e.preventDefault()
    const items = [...(list.current?.querySelectorAll<HTMLElement>('[role="option"]') ?? [])]
    const at = items.indexOf(document.activeElement as HTMLElement)
    items[Math.min(items.length - 1, Math.max(0, at + (e.key === 'ArrowDown' ? 1 : -1)))]?.focus()
  }
  return (
    <>
      <button ref={chip} className="chip lane-chip" aria-haspopup="listbox" aria-expanded={open} title="Lanes" onClick={() => setOpen(o => !o)}>
        <GitFork size={12} /><span className="lane-label">{rows[on]?.name ?? ''}</span><span className="lane-of">{on + 1} of {rows.length}</span><ChevronUp size={12} />
      </button>
      {open && (
        <ul ref={list} className="lane-list" role="listbox" aria-label="Lanes" onKeyDown={onListKey}>
          {rows.map((r, i) => (
            <li key={i} role="option" aria-selected={r.state === 'on'} tabIndex={-1} className={r.state} onClick={() => pick(r)}
              onKeyDown={e => {
                if (e.key === 'Enter' || e.key === ' ') {
                  e.preventDefault()
                  pick(r)
                }
              }}>
              <i aria-hidden="true" /><span className="lane-label">{r.name}</span><span className="lane-steps">{stepsWord(r.steps)}</span>
            </li>
          ))}
        </ul>
      )}
    </>
  )
}
