// Writes what the TypeScript side says into desktop/fixtures/expected/*.json. Run from the repo root:
//   node desktop/fixtures/generate.ts
// Run it after changing src/core, ui/src/graph.ts, example/, docs/demo or a case under desktop/fixtures/cases, then run the desktop tests.
import { mkdir, rm, writeFile } from 'node:fs/promises'
import { dirname, join } from 'node:path'
import { dumpBeats } from './beats.ts'
import { dumpChannels } from './channels.ts'
import { dumpCompareChoices, dumpCompareUi, dumpFlowDiffs, dumpRunCompareText, dumpSwapPlans } from './compare.ts'
import { dumpFolder, expectedPath, fixtureDirs } from './dump.ts'
import { dumpFolderRules } from './folders.ts'
import { dumpDependents } from './dependents.ts'
import { dumpDetect, dumpHighlight } from './detect.ts'
import { dumpNewSketches } from './sketches.ts'
import { dumpEditLabels } from './editlabel.ts'
import { dumpFailures, dumpFailuresView } from './failures.ts'
import { dumpUsedBy } from './usedby.ts'
import { dumpFormula } from './formula.ts'
import { dumpGeometry } from './geometry.ts'
import { buildTrail, dumpHistory } from './history.ts'
import { dumpCode } from './code.ts'
import { dumpKinds } from './kinds.ts'
import { dumpCapacity, dumpCurveLabels, dumpCurvePoses, dumpCurves, dumpSeparateLanes, dumpHits, dumpLaneLabels, dumpLanes, dumpParts, dumpPoses } from './lanes.ts'
import { dumpLayout } from './layout.ts'
import { dumpLook } from './look.ts'
import { dumpMermaid } from './mermaid.ts'
import { dumpNumbers } from './numbers.ts'
import { dumpOutline } from './outline.ts'
import { dumpPairs } from './pairs.ts'
import { dumpLayoutLanes, dumpTrunks } from './trunks.ts'
import { dumpPerf, dumpPerfView } from './perf.ts'
import { dumpStates } from './states.ts'
import { dumpCaptions, dumpStops } from './structure.ts'
import { dumpOps } from './ops.ts'
import { dumpOrtho } from './ortho.ts'
import { dumpYamlView } from './yamlview.ts'
import { dumpYamlWrite } from './yaml-write.ts'
import { dumpNavigation, dumpScenes } from './scene.ts'

const write = async (name: string, data: unknown) => {
  await mkdir(dirname(expectedPath(name)), { recursive: true })
  await writeFile(expectedPath(name), `${JSON.stringify(data, null, 2)}\n`)
  console.log(`wrote ${name}`)
}

/** Like write, with an array of numbers (a point of a lane) on one line: the dumps of lanes have thousands of them. */
const writeCompact = async (name: string, data: unknown) => {
  await mkdir(dirname(expectedPath(name)), { recursive: true })
  const text = JSON.stringify(data, null, 2).replace(/\[\s*(-?[\d.e+-]+(?:,\s*-?[\d.e+-]+)*)\s*\]/g, (_, numbers: string) => `[${numbers.replace(/\s+/g, '')}]`)
  await writeFile(expectedPath(name), `${text}
`)
  console.log(`wrote ${name}`)
}

for (const [name, dir] of Object.entries(fixtureDirs())) await write(name, await dumpFolder(dir))
await write('folder-rules', dumpFolderRules())
await write('geometry', dumpGeometry())
await write('ortho', dumpOrtho())
await write('appearance', await dumpLook())
await write('placement', await dumpLayout())
await write('scenes', await dumpScenes())
await write('navigation', await dumpNavigation())
await write('mermaid', await dumpMermaid())
await write('yaml-write', await dumpYamlWrite())
await write('ops', await dumpOps())
await write('dependents', await dumpDependents())
await write('usedby', await dumpUsedBy())
await write('beats', dumpBeats())
await write('outline', await dumpOutline())
await write('formula', dumpFormula())
await write('numbers', dumpNumbers())
await write('code', await dumpCode())
await write('perf-runs', await dumpPerf())
await write('perf-view', await dumpPerfView())
await write('failures-core', await dumpFailures())
await write('failures-view', await dumpFailuresView())
await write('stops', await dumpStops())
await write('captions', await dumpCaptions())
await write('state-folds', await dumpStates())
await write('channel-folds', await dumpChannels())
await write('history', await dumpHistory())
await write('editlabel', dumpEditLabels())
await write('kinds', dumpKinds())
await write('pair-lines', await dumpPairs())
await write('lanes/rest', dumpLanes())
await write('lanes/poses', dumpPoses())
await write('lanes/capacity', dumpCapacity())
await write('lanes/hits', dumpHits())
await write('lanes/labels', dumpLaneLabels())
await write('lanes/separate', await dumpSeparateLanes())
await write('lanes/parts', await dumpParts())
await writeCompact('lanes/curves', dumpCurves())
await writeCompact('lanes/curve-poses', dumpCurvePoses())
await writeCompact('lanes/curve-labels', dumpCurveLabels())
await writeCompact('trunks', await dumpTrunks())
await write('layout-lanes', await dumpLayoutLanes())
await write('sketches', dumpNewSketches())
await write('detect', dumpDetect())
await write('highlight', dumpHighlight())
await write('flow-diffs', await dumpFlowDiffs())
await write('run-compare-text', dumpRunCompareText())
await write('compare-choices', await dumpCompareChoices())
await write('swap-plans', dumpSwapPlans())
await write('compare-ui', await dumpCompareUi())
await write('yaml-view', await dumpYamlView())

// The sample trail: the step and blob files the TypeScript store writes, for the C# store to read.
const trailDir = join(dirname(expectedPath('history')), 'history-trail')
await rm(trailDir, { recursive: true, force: true })
for (const [rel, bytes] of Object.entries((await buildTrail()).files)) {
  await mkdir(dirname(join(trailDir, rel)), { recursive: true })
  await writeFile(join(trailDir, rel), bytes)
}
console.log('wrote history-trail')
