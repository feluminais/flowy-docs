import { useEffect, useRef, useState } from 'react'

/** Longest the page waits to be told of a move when the browser gives no animation frame (a tab in the background, or a pane that is not drawn). */
const FRAME_FALLBACK_MS = 34

const MOVING_KEYS = new Set(['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End', 'PageUp', 'PageDown'])

/**
 * The slider of the load of a run. The thumb follows the pointer at once, from a value of its own while it is held. What the page is told is the latest value and once a frame at
 * most (a mouse can make a thousand input events a second, and each change of load works out the run again and draws the lines again), so a drag costs the same however fast it
 * goes. On letting go the thumb goes to where the page put it, which is a tested level when it was close to one.
 */
export function RangeSlider({ value, min, max, label, text, onMove, onTouch }: {
  value: number
  min: number
  max: number
  label: string
  /** The load in words, for a screen reader. */
  text: string
  /** The latest value the thumb was dragged to, at most once a frame. */
  onMove: (value: number) => void
  /** The slider was pressed, or a key that moves it was. */
  onTouch?: () => void
}) {
  const [held, setHeld] = useState<number>()
  const latest = useRef(value)
  const move = useRef(onMove)
  move.current = onMove
  const pending = useRef<{ frame: number; timer: ReturnType<typeof setTimeout> }>(undefined)
  const unlisten = useRef<() => void>(undefined)
  const flush = () => {
    if (!pending.current) return
    cancelAnimationFrame(pending.current.frame)
    clearTimeout(pending.current.timer)
    pending.current = undefined
    move.current(latest.current)
  }
  useEffect(() => () => {
    unlisten.current?.()
    if (!pending.current) return
    cancelAnimationFrame(pending.current.frame)
    clearTimeout(pending.current.timer)
  }, [])
  const release = () => {
    unlisten.current?.()
    flush() // the last place the thumb was at is told before it lets go
    setHeld(undefined)
  }
  return (
    <input type="range" min={min} max={max} step="any" value={held ?? value} aria-label={label} aria-valuetext={text}
      onKeyDown={e => { if (MOVING_KEYS.has(e.key)) onTouch?.() }} // not on focus: Tab through it, or a focus put there by the page, is not a choice of dial
      onPointerDown={() => {
        onTouch?.()
        unlisten.current?.()
        const onUp = () => release()
        const clear = () => {
          window.removeEventListener('pointerup', onUp)
          window.removeEventListener('pointercancel', onUp)
          if (unlisten.current === clear) unlisten.current = undefined
        }
        unlisten.current = clear
        window.addEventListener('pointerup', onUp)
        window.addEventListener('pointercancel', onUp)
      }}
      onKeyUp={release}
      onBlur={release}
      onChange={e => {
        latest.current = Number(e.target.value)
        setHeld(latest.current)
        if (!pending.current) pending.current = { frame: requestAnimationFrame(flush), timer: setTimeout(flush, FRAME_FALLBACK_MS) }
      }} />
  )
}
