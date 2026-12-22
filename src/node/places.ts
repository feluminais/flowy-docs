import { realpathSync } from 'node:fs'
import { realpath } from 'node:fs/promises'
import { basename, dirname, join, resolve, sep } from 'node:path'

const fold = (path: string) => (process.platform === 'win32' || process.platform === 'darwin' ? path.toLowerCase() : path)

/** Whether the real path `place` is the real path `root` or inside it. */
function within(root: string, place: string): boolean {
  const [r, p] = [fold(root), fold(place)]
  return p === r || p.startsWith(r.endsWith(sep) ? r : r + sep)
}

const isMissing = (e: unknown): boolean => {
  const code = (e as NodeJS.ErrnoException).code
  return code === 'ENOENT' || code === 'ENOTDIR'
}

/** Where `rel` really is: the real path of the file, or of the nearest folder above it that exists, with the rest of the path put back. */
export async function realPlace(dir: string, rel: string): Promise<string> {
  let path = join(dir, rel)
  const rest: string[] = []
  for (;;) {
    try {
      return join(await realpath(path), ...rest)
    } catch (e) {
      if (!isMissing(e)) throw e
      const parent = dirname(path)
      if (parent === path) return join(path, ...rest)
      rest.unshift(basename(path))
      path = parent
    }
  }
}

/** `realPlace` for callers that can't wait. */
function realPlaceSync(dir: string, rel: string): string {
  let path = join(resolve(dir), rel)
  const rest: string[] = []
  for (;;) {
    try {
      return join(realpathSync(path), ...rest)
    } catch (e) {
      if (!isMissing(e)) throw e
      const parent = dirname(path)
      if (parent === path) return join(path, ...rest)
      rest.unshift(basename(path))
      path = parent
    }
  }
}

/**
 * Whether `rel` leads out of the model folder: it, or a folder on the way to it, is a link to somewhere that is not inside the folder. A link that stays inside is fine, and
 * so is a model folder that is itself opened through a link, since both sides are compared by their real paths. A cloned repository can hold such a link, so
 * nothing is read through it and nothing is written through it.
 */
export async function pointsOutside(dir: string, rel: string, realRoot?: string): Promise<boolean> {
  return !within(realRoot ?? (await realPlace(dir, '')), await realPlace(dir, rel))
}

/** Whether `rel` stays inside the folder `dir` (see `pointsOutside`). A path that can't be followed, such as a loop of links, does not. */
export function staysInside(dir: string, rel: string): boolean {
  try {
    return within(realPlaceSync(dir, ''), realPlaceSync(dir, rel))
  } catch {
    return false
  }
}
