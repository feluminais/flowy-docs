import { useEffect, useLayoutEffect, useRef, useState } from 'react'
import type { KeyboardEvent as ReactKeyboardEvent } from 'react'
import type { LaneRow } from '../../src/core/captions.ts'

/** "1 step", "2 steps". */
const stepsWord = (n: number) => (n === 1 ? '1 step' : `${n} steps`)

/**
 * The context-window list of every flow path of a branch, anchored directly above the branch path button on the progress bar.
 * Picking a path goes to its first stop (`onPick`); Esc or a click elsewhere closes the list.
 */
export function PathList({ rows, anchor, onPick, onClose }: { rows: LaneRow[]; anchor: HTMLElement; onPick: (stop: number) => void; onClose: () => void }) {
  const list = useRef<HTMLUListElement>(null)
  const [pos, setPos] = useState<{ left: number; bottom: number } | null>(null)
  useLayoutEffect(() => {
    const place = () => {
      const rect = anchor.getBoundingClientRect()
      const width = list.current?.offsetWidth ?? 240
      const margin = 8
      const center = rect.left + rect.width / 2
      const left = Math.max(margin, Math.min(window.innerWidth - width - margin, center - width / 2))
      const bottom = Math.max(margin, window.innerHeight - rect.top + 6)
      setPos({ left, bottom })
    }
    place()
    window.addEventListener('resize', place)
    return () => window.removeEventListener('resize', place)
  }, [anchor, rows.length])
  useEffect(() => {
    // Esc closes the list ahead of the player's keys.
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return
      e.stopPropagation()
      onClose()
    }
    const onDown = (e: PointerEvent) => {
      if (e.target instanceof Node && !list.current?.contains(e.target) && !(e.target instanceof Element && e.target.closest('.branch-pick'))) onClose()
    }
    window.addEventListener('keydown', onKey, true)
    window.addEventListener('pointerdown', onDown, true)
    list.current?.querySelector<HTMLElement>('[aria-selected="true"], [role="option"]')?.focus({ preventScroll: true })
    return () => {
      window.removeEventListener('keydown', onKey, true)
      window.removeEventListener('pointerdown', onDown, true)
    }
  }, [onClose])
  const pick = (r: LaneRow) => {
    onClose()
    if (r.first >= 0) onPick(r.first)
  }
  const onListKey = (e: ReactKeyboardEvent) => {
    if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return
    e.preventDefault()
    const items = [...(list.current?.querySelectorAll<HTMLElement>('[role="option"]') ?? [])]
    const at = items.indexOf(document.activeElement as HTMLElement)
    items[Math.min(items.length - 1, Math.max(0, at + (e.key === 'ArrowDown' ? 1 : -1)))]?.focus()
  }
  return (
    <ul ref={list} className="lane-list" role="listbox" aria-label="Flow paths" style={pos ? { left: pos.left, bottom: pos.bottom } : undefined} onKeyDown={onListKey}>
      {rows.map((r, i) => (
        <li key={i} role="option" aria-selected={r.state === 'on'} tabIndex={-1} className={r.state === 'on' ? 'on' : undefined} onClick={() => pick(r)}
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
  )
}
