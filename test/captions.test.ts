import { test } from 'node:test'
import assert from 'node:assert/strict'
import { captionOf, laneRows, LEGEND, progressOf } from '../src/core/captions.ts'
import type { Flow, Step } from '../src/core/model.ts'
import { otherLaneSteps, stopIndexOf, stopsOf } from '../src/core/structure.ts'

const step = (extra: Partial<Step> = {}): Step => ({ from: 'a', to: 'b', text: 't', ...extra })
const flowOf = (groups: Flow['groups'] | undefined, steps: Step[]): Flow => ({ name: 'F', view: 'root', ...(groups ? { groups } : {}), steps })
const captions = (flow: Flow) => stopsOf(flow).map(s => captionOf(flow, s))

// The example of the design: a repeat of two steps, a branch of two lanes (two steps and one), and a parallel group of two lanes.
const example = flowOf({ charge: { kind: 'repeat', times: '3', text: 'Backs off' }, outcome: { kind: 'branch' }, tell: { kind: 'parallel' } }, [
  step({ group: 'charge' }), step({ group: 'charge' }),
  step({ group: 'outcome', lane: 'Card accepted' }), step({ group: 'outcome' }), step({ group: 'outcome', lane: 'Card declined' }),
  step({ group: 'tell', lane: 'Billing' }), step({ group: 'tell', lane: 'Dispatch' }),
])

test('a repeat says how often, and what it has: times is a rule, until makes it a limit, and either may be missing', () => {
  const chip = (g: Record<string, string>) => captions(flowOf({ r: { kind: 'repeat', ...g } }, [step({ group: 'r' })]))[0]
  assert.equal(chip({ times: '3' }).chip, 'Repeats 3 times')
  assert.equal(chip({ until: 'it works' }).chip, 'Repeats until it works')
  assert.equal(chip({ times: '3', until: 'it works' }).chip, 'Repeats up to 3 times, until it works')
  assert.equal(chip({ text: 'only words' }).chip, 'Repeats')
  assert.deepEqual(chip({ times: '3', text: ' Backs off ' }), { chip: 'Repeats 3 times', text: 'Backs off', tabs: [], tab: -1, lanes: [], marks: ['×3'] })
  assert.deepEqual(chip({ times: '3', until: 'it works' }).marks, ['up to 3 times'])
  assert.deepEqual(chip({ until: 'x' }).marks, ['until x'])
  assert.deepEqual(chip({}).marks, [''])
})

test('a branch says how many lanes it has and which one this stop is in', () => {
  const [a, b, c] = captions(example).slice(2, 5)
  assert.deepEqual(a, { chip: 'One of 2', text: '', tabs: ['Card accepted', 'Card declined'], tab: 0, lanes: [], marks: [''] })
  assert.equal(b.tab, 0)
  assert.deepEqual({ tab: c.tab, marks: c.marks }, { tab: 1, marks: [''] })
  const one = captions(flowOf({ b: { kind: 'branch' } }, [step({ group: 'b', lane: 'A courier is wanted' })]))[0]
  assert.deepEqual({ chip: one.chip, tabs: one.tabs }, { chip: 'Only if', tabs: ['A courier is wanted'] })
})

test('parallel lanes are named by step, and a lane that has run out is left out', () => {
  const flow = flowOf({ p: { kind: 'parallel' } }, [step({ group: 'p', lane: 'a' }), step({ group: 'p' }), step({ group: 'p', lane: 'b' }), step({ group: 'p', lane: 'c' }), step({ group: 'p' })])
  const [first, second] = captions(flow)
  assert.deepEqual(first, { chip: 'At the same time, 3 lanes', text: '', tabs: [], tab: -1, lanes: ['a', 'b', 'c'], marks: ['a', 'b', 'c'] })
  assert.deepEqual({ lanes: second.lanes, marks: second.marks }, { lanes: ['a', 'c'], marks: ['a', 'c'] })
  assert.equal(captions(flowOf({ p: { kind: 'parallel' } }, [step({ group: 'p', lane: 'only' })]))[0].chip, 'At the same time')
})

test('a stop in no group says nothing', () => {
  assert.deepEqual(captionOf(example, stopsOf(flowOf(undefined, [step()]))[0]), { chip: '', text: '', tabs: [], tab: -1, lanes: [], marks: [''] })
})

test('the progress bar has a column for each stop, the lanes of a branch on rows of their own, and a bracket for each group', () => {
  assert.deepEqual(progressOf(example, stopsOf(example)), {
    cols: 5,
    rows: 2,
    cells: [
      { stop: 0, col: 0, row: 0, title: '', group: 0 }, { stop: 1, col: 1, row: 0, title: '', group: 0 },
      { stop: 2, col: 2, row: 0, title: 'Card accepted', group: 1 }, { stop: 3, col: 3, row: 0, title: 'Card accepted', group: 1 }, { stop: 4, col: 2, row: 1, title: 'Card declined', group: 1 },
      { stop: 5, col: 4, row: 0, title: 'Billing + Dispatch', group: 2 },
    ],
    brackets: [
      { kind: 'repeat', from: 0, to: 1, text: '×3', title: 'Repeats 3 times', lanes: [], maybe: false },
      { kind: 'branch', from: 2, to: 3, text: '', title: 'Alternatives: only one of these lanes happens', lanes: ['Card accepted', 'Card declined'], maybe: false },
      { kind: 'parallel', from: 4, to: 4, text: 'same time', title: 'The lanes happen at the same time: each stop shows the next step of every lane', lanes: [], maybe: false },
    ],
  })
  const plain = flowOf(undefined, [step(), step()])
  assert.deepEqual(progressOf(plain, stopsOf(plain)), { cols: 2, rows: 1, cells: [{ stop: 0, col: 0, row: 0, title: '', group: -1 }, { stop: 1, col: 1, row: 0, title: '', group: -1 }], brackets: [] })
  const lone = flowOf({ b: { kind: 'branch' } }, [step({ group: 'b', lane: 'x' })])
  const [only] = progressOf(lone, stopsOf(lone)).brackets
  assert.deepEqual([only.text, only.title, only.lanes], ['', 'Happens only if: x', ['x']])
})

test('a repeat with an until is drawn as one that may stop early, and one with only times as a rule', () => {
  const bracket = (g: Record<string, string>) => {
    const flow = flowOf({ r: { kind: 'repeat', ...g } }, [step({ group: 'r' })])
    return progressOf(flow, stopsOf(flow)).brackets[0]
  }
  assert.deepEqual([bracket({ times: '3' }).text, bracket({ times: '3' }).maybe], ['×3', false])
  assert.deepEqual([bracket({ times: '3', until: 'it works' }).text, bracket({ times: '3', until: 'it works' }).maybe], ['up to 3 times', true])
  assert.deepEqual([bracket({ until: 'it works' }).text, bracket({ until: 'it works' }).maybe, bracket({ until: 'it works' }).title], ['', true, 'Repeats until it works'])
})

test('stopIndexOf finds the stop that holds a step, and answers the first stop for a step that is nowhere', () => {
  const stops = stopsOf(example)
  assert.equal(stopIndexOf(stops, 6), 5)
  assert.equal(stopIndexOf(stops, 4), 4)
  assert.equal(stopIndexOf(stops, 99), 0)
})

test('otherLaneSteps names the steps of the lanes a branch stop is not in, and nothing outside a branch', () => {
  const stops = stopsOf(example)
  assert.deepEqual(otherLaneSteps(stops, 2), [4])
  assert.deepEqual(otherLaneSteps(stops, 3), [4])
  assert.deepEqual(otherLaneSteps(stops, 4), [2, 3])
  assert.deepEqual(otherLaneSteps(stops, 0), [])
  assert.deepEqual(otherLaneSteps(stops, 5), [])
  assert.deepEqual(otherLaneSteps(stops, 99), [])
})

test('the legend names each kind of group and the two things that are not groups, in words a reader can follow', () => {
  assert.deepEqual(LEGEND.map(r => r.kind), ['repeat', 'branch', 'parallel', null, null])
  assert.deepEqual(LEGEND.map(r => r.title), ['Repeat', 'Branch', 'Same time', 'The bar', 'The label on a line'])
  for (const row of LEGEND) assert.ok(row.text.length > 30 && !/at once/i.test(row.text), row.title)
})

test('laneRows gives each lane of a branch its steps, its first stop and whether it has played', () => {
  const stops = stopsOf(example)
  const progress = progressOf(example, stops)
  const branch = progress.brackets.findIndex(b => b.kind === 'branch')
  assert.deepEqual(laneRows(progress, branch, 4), [
    { name: 'Card accepted', steps: 2, first: 2, state: 'done' },
    { name: 'Card declined', steps: 1, first: 4, state: 'on' },
  ])
  assert.deepEqual(laneRows(progress, branch, 2).map(r => r.state), ['on', 'next'])
  assert.deepEqual(laneRows(progress, branch, 0).map(r => r.state), ['next', 'next'])
  assert.deepEqual(laneRows(progress, branch, stops.length - 1).map(r => r.state), ['done', 'done'])
})

test('the legend says the box holds the lane you are in and its chip lists every lane', () => {
  const text = (title: string) => LEGEND.find(r => r.title === title)?.text
  assert.equal(text('Branch'), 'Only one lane happens. The box holds the lane you are in, and its chip lists every lane. The lanes you are not in are dashed on the canvas.')
  assert.equal(text('The bar'), 'One cell for each stop. A box holds the stops of each group, and the line under it says what the group is. Point at one for more.')
})
