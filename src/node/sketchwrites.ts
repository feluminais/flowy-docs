import { existsSync } from 'node:fs'
import { mkdir, rm } from 'node:fs/promises'
import { isSketchId, sketchFolder, SKETCHES_FOLDER } from '../core/sketches.ts'
import type { Model } from '../core/model.ts'
import { modelFiles } from '../core/modelfiles.ts'
import { hasSketch, sketchDir } from './sketches.ts'
import { OutsideFolder, saveFiles } from './files.ts'
import { pointsOutside } from './places.ts'

/** Writes sketch `id` of the model folder `dir` as `model`'s files, in `sketches/`. Refused when the sketch is there already, the id can't be a folder name, or the target points outside `dir`. */
export async function createSketch(dir: string, id: string, model: Model): Promise<void> {
  if (!isSketchId(id)) throw new Error(`"${id}" can't be a sketch id: use lowercase letters, digits and dashes, not starting with a dash.`)
  const rel = sketchFolder(id)
  if (await pointsOutside(dir, SKETCHES_FOLDER)) throw new OutsideFolder(SKETCHES_FOLDER)
  if (await pointsOutside(dir, rel)) throw new OutsideFolder(rel)
  const at = sketchDir(dir, id)
  if (existsSync(at)) throw new Error(`There is a sketch "${id}" already.`)
  await mkdir(at, { recursive: true })
  try {
    if (await pointsOutside(dir, rel)) throw new OutsideFolder(rel)
    await saveFiles(at, Object.entries(modelFiles(model)).map(([fileRel, text]) => ({ rel: fileRel, text, expected: null })))
  } catch (e) {
    if (!(await pointsOutside(dir, rel))) await rm(at, { recursive: true, force: true })
    throw e
  }
}

/** Removes sketch `id` of the model folder `dir` with every file in it. Refused when there is no such sketch or the target points outside `dir`. */
export async function deleteSketch(dir: string, id: string): Promise<void> {
  if (!hasSketch(dir, id)) throw new Error(`There is no sketch "${id}".`)
  const rel = sketchFolder(id)
  if (await pointsOutside(dir, rel)) throw new OutsideFolder(rel)
  await rm(sketchDir(dir, id), { recursive: true })
}
