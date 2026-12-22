import { expect } from '@playwright/test'
import type { Locator, Page } from '@playwright/test'

// Waits on what the page has drawn, never on the clock: a slow machine then takes longer and gives the same answer.

/** Waits until the page has drawn `n` more frames, so what was just asked of it is on screen. */
export const frames = (page: Page, n = 3): Promise<void> =>
  page.evaluate(count => new Promise<void>(done => {
    const tick = (left: number) => (left > 0 ? requestAnimationFrame(() => tick(left - 1)) : done())
    tick(count)
  }), n)

/** Waits until `read` has given the same answer for fifteen frames, and gives that answer: a view that fits itself, lines that spread. */
export async function atRest<T>(page: Page, read: () => Promise<T>): Promise<T> {
  let last = await read()
  for (let same = 0; same < 5;) {
    await frames(page)
    const now = await read()
    same = JSON.stringify(now) === JSON.stringify(last) ? same + 1 : 0
    last = now
  }
  return last
}

/** Where the view and its shapes are, for `atRest`. */
export const layout = (page: Page) => (): Promise<(string | null)[]> =>
  page.evaluate(() => [...document.querySelectorAll('.react-flow__viewport, .react-flow__node')].map(el => el.getAttribute('style')))

/** Waits until a dot is well on its way along its line. */
export async function onItsWay(dot: Locator): Promise<void> {
  const from = await dot.boundingBox()
  await expect.poll(async () => {
    const at = await dot.boundingBox()
    return from && at ? Math.hypot(at.x - from.x, at.y - from.y) : 0
  }, { intervals: [30] }).toBeGreaterThan(10)
}
