import { existsSync } from 'node:fs'
import { readdir, readFile, stat } from 'node:fs/promises'
import { basename, dirname, join, resolve } from 'node:path'
import { isSketchId, sketchFolder, SKETCHES_FOLDER } from '../core/sketches.ts'
import type { SketchInfo } from '../core/sketches.ts'
import { MAX_FILE_BYTES, projectName } from '../core/model.ts'
import { parseModelFile } from '../core/modelfiles.ts'
import { staysInside } from './places.ts'

/** The model folder a sketch folder belongs to: `dir` is `<model>/sketches/<id>` and `<model>` holds a model.yaml. Undefined when `dir` is no sketch. */
export function modelOfSketch(dir: string): string | undefined {
  const full = resolve(dir)
  const sketches = dirname(full)
  if (basename(sketches) !== SKETCHES_FOLDER || !isSketchId(basename(full))) return undefined
  const model = dirname(sketches)
  return existsSync(join(model, 'model.yaml')) ? model : undefined
}

/** The folder a shape's `code` and `links` paths start from: the one that holds the model folder, which for a sketch is the one that holds its model's. */
export const repoOf = (dir: string): string => dirname(modelOfSketch(dir) ?? resolve(dir))

/** Where sketch `id` of the model folder `dir` is, or would be made. */
export const sketchDir = (dir: string, id: string): string => join(resolve(dir), sketchFolder(id))

/** Whether the model folder `dir` has sketch `id`: its folder stays inside `dir` and holds a model.yaml. */
export const hasSketch = (dir: string, id: string): boolean =>
  isSketchId(id) && staysInside(dir, sketchFolder(id)) && staysInside(dir, `${sketchFolder(id)}/model.yaml`) && existsSync(join(sketchDir(dir, id), 'model.yaml'))

/** The `name:` of the model.yaml in the model folder `dir`: "" when it has none, points outside, exceeds the size cap, or can't be read. */
export async function nameOfModel(dir: string): Promise<string> {
  try {
    if (!staysInside(dir, 'model.yaml')) return ''
    const file = join(dir, 'model.yaml')
    if ((await stat(file)).size > MAX_FILE_BYTES) return ''
    return projectName(parseModelFile(await readFile(file, 'utf8')))
  } catch {
    return ''
  }
}

/** The name a sketch's model.yaml gives it, or its id when the file has none or can't be read. */
const nameOf = async (dir: string, id: string): Promise<string> => (await nameOfModel(sketchDir(dir, id))) || id

/** The sketches of the model folder `dir`, by id: each folder in `sketches/` whose name is an id and that holds a model.yaml inside `dir`. None when there is no such folder. */
export async function listSketches(dir: string): Promise<SketchInfo[]> {
  if (!staysInside(dir, SKETCHES_FOLDER)) return []
  const entries = await readdir(join(resolve(dir), SKETCHES_FOLDER), { withFileTypes: true }).catch(() => [])
  const ids = entries.filter(e => e.isDirectory() && hasSketch(dir, e.name)).map(e => e.name).sort()
  return await Promise.all(ids.map(async id => ({ id, name: await nameOf(dir, id) })))
}
