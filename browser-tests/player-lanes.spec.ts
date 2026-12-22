import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import type { Step } from '../src/core/model.ts'
import { serveModel, systems } from './serve.ts'

// A branch with many lanes on the player: one box on the bar however many lanes there are, a chip that names the lane on show, and a list of every lane.

const step = (text: string, extra: Partial<Step> = {}): Step => ({ from: 'a', to: 'b', text, ...extra })
const SIX = ['The card is accepted', 'The card is declined', 'The bank asks for a code', 'The code times out', 'The card has expired', 'The bank is down']
const TWENTY = Array.from({ length: 20 }, (_, i) => `Lane ${i + 1} has a long name that goes on and on past any card width`)

const MODEL = () => {
  const model = systems(['a', 'b'], [{ from: 'a', to: 'b', label: 'Pays' }])
  model.flows = {
    six: {
      name: 'Six ways', view: 'root', groups: { outcome: { kind: 'branch' } }, steps: [
        step('Takes the payment'),
        ...SIX.flatMap((lane, i) => i === 0
          ? [step('Hands the order on', { group: 'outcome', lane }), step('Confirms it', { group: 'outcome' })]
          : [step(`Step of ${lane}`, { group: 'outcome', lane })]),
        step('Carries on'),
      ],
    },
    twenty: {
      name: 'Twenty ways', view: 'root', groups: { outcome: { kind: 'branch' } }, steps: [
        step('Takes the payment'),
        ...TWENTY.map(lane => step(`Step of ${lane}`, { group: 'outcome', lane })),
      ],
    },
    only: {
      name: 'Only a branch', view: 'root', groups: { outcome: { kind: 'branch' } }, steps: SIX.slice(0, 3).map(lane => step(`Step of ${lane}`, { group: 'outcome', lane })),
    },
  }
  return serveModel(model, 'flowy-player-lanes-')
}

let site: Awaited<ReturnType<typeof MODEL>>
test.beforeAll(async () => { site = await MODEL() })
test.afterAll(async () => { await site.close() })

const player = (page: Page) => page.locator('.player')
const bar = (page: Page) => player(page).locator('.progress')
const box = (page: Page) => bar(page).locator('.grp.branch')

/** Opens a flow with Autoplay off and steps to stop `stop` (0-based). */
async function openAt(page: Page, flow: string, stop = 0) {
  await page.addInitScript(() => localStorage.setItem('flowy.autoplay', 'off'))
  await page.goto(`${site.url}#root/${flow}`)
  await player(page).waitFor()
  for (let k = 0; k < stop; k++) await player(page).getByRole('button', { name: 'Next' }).click()
  await expect(player(page)).toContainText(`Step ${stop + 1} of`)
}

test('A branch of six lanes is one box with one row of cells', async ({ page }) => {
  await openAt(page, 'six', 3) // the step of the second path
  await expect(box(page)).toHaveCount(1)
  await expect(bar(page).locator('.fork')).toHaveCount(0)
  await expect(box(page).locator('.cell')).toHaveCount(1)
  await expect(box(page)).toContainText('Path 2 of 6')
  await expect(box(page).locator('.lane-dots')).toHaveCount(0)
})

test('The first lane shows its own cells', async ({ page }) => {
  await openAt(page, 'six', 1)
  await expect(box(page).locator('.cell')).toHaveCount(2)
  await expect(box(page)).toContainText('Path 1 of 6')
})

test('Outside the branch its box says how many paths', async ({ page }) => {
  await openAt(page, 'six', 0)
  await expect(box(page)).toContainText('6 paths')
})

test('A branch of twenty lanes keeps the bar one height, with no dots', async ({ page }) => {
  await openAt(page, 'six', 1)
  const six = (await bar(page).boundingBox())!.height
  await openAt(page, 'twenty', 1)
  await expect(box(page)).toContainText('Path 1 of 20')
  await expect(box(page).locator('.lane-dots')).toHaveCount(0)
  expect(Math.abs((await bar(page).boundingBox())!.height - six)).toBeLessThanOrEqual(1)
  expect(six).toBeLessThanOrEqual(56) // a box and its clickable path button, one row however many paths
})

test('A flow that is only a branch fills the bar with its box', async ({ page }) => {
  await openAt(page, 'only', 0)
  const whole = (await bar(page).boundingBox())!
  const inner = (await box(page).boundingBox())!
  expect(Math.abs(inner.width - whole.width)).toBeLessThanOrEqual(12) // the box keeps its small margin
})

const pick = (page: Page) => box(page).getByRole('button', { name: 'Flow paths' })
const list = (page: Page) => page.getByRole('listbox', { name: 'Flow paths' })

test('The branch button opens the list of flow paths', async ({ page }) => {
  await openAt(page, 'six', 3)
  await expect(player(page)).toContainText('The card is declined')
  await expect(pick(page)).toContainText('Path 2 of 6')
  const playerBefore = (await player(page).boundingBox())!.height
  const btnBox = (await pick(page).boundingBox())!
  expect(btnBox.height).toBeGreaterThanOrEqual(22)
  await pick(page).click()
  await expect(list(page).getByRole('option')).toHaveCount(6)
  expect(Math.abs((await player(page).boundingBox())!.height - playerBefore)).toBeLessThanOrEqual(1)
  const listBox = (await list(page).boundingBox())!
  expect(listBox.y + listBox.height).toBeLessThanOrEqual(btnBox.y)
  await expect(list(page).getByRole('option', { selected: true })).toContainText('The card is declined')
  await expect(list(page).getByRole('option').first()).toContainText('2 steps')
  await expect(list(page).getByRole('option').nth(1)).toContainText('1 step')
})

test('Picking a path goes to its first step', async ({ page }) => {
  await openAt(page, 'six', 3)
  await pick(page).click()
  await list(page).getByRole('option').nth(3).click()
  await expect(list(page)).toHaveCount(0)
  await expect(player(page)).toContainText('Step of The code times out')
  await expect(pick(page)).toContainText('Path 4 of 6')
})

test('Escape closes the flow paths list and the flow stays open', async ({ page }) => {
  await openAt(page, 'six', 3)
  await pick(page).click()
  await page.keyboard.press('Escape')
  await expect(list(page)).toHaveCount(0)
  await expect(player(page)).toBeVisible()
})

test('The lanes no longer show as tabs on the card', async ({ page }) => {
  await openAt(page, 'six', 3)
  await expect(player(page).locator('.tabs')).toHaveCount(0)
})

test.describe('in a comparison', () => {
  test.use({ viewport: { width: 1100, height: 800 } }) // the panes side by side, each under 560 wide
  test("A compared pane's strip is narrow: its bar is on its own line", async ({ page }) => {
    await page.addInitScript(() => localStorage.setItem('flowy.autoplay', 'off'))
    await page.goto(`${site.url}#root/compare/six/twenty`)
    const pane = page.locator('.pane .player').first()
    await pane.waitFor()
    const bar = (await pane.locator('.progress').boundingBox())!
    const next = pane.getByRole('button', { name: 'Next' })
    expect(bar.y + bar.height).toBeLessThanOrEqual((await next.boundingBox())!.y)
    expect((await next.locator('.word').boundingBox())!.width).toBeLessThanOrEqual(1)
  })
})
