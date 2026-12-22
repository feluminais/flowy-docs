import { randomBytes } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { basename, dirname, join } from 'node:path'
import * as vscode from 'vscode'
import { changedMessage, openTarget, requestOf, responseMessage, revealMessage, textToCopy, urlToOpen } from '../../src/core/host.ts'
import type { OpenTarget, Request, Target } from '../../src/core/host.ts'
import { repoOf } from '../../src/node/sketches.ts'
import { applyWrite } from '../../src/node/writes.ts'
import { webviewPage } from './page.ts'
import { repoFile } from './paths.ts'
import { stateOf } from './state.ts'

/** The kind of panel the extension makes, which VS Code remembers across restarts. */
export const VIEW_TYPE = 'flowy.docs'

/** A panel that is showing a folder. */
export type Docs = {
  /** Ask the canvas to show a shape or a flow. Held back until the page has loaded, so asking right after opening is safe. */
  reveal: (target: Target) => void
}

/** The panels that are open, by the folder they show, so a second command reveals the one there is. */
const open = new Map<string, { panel: vscode.WebviewPanel; docs: Docs }>()

/** What the canvas asked for: the folder's State, or a write, answered the way the local server answers it. */
async function answer(dir: string, request: Request): Promise<unknown> {
  if (request.op === 'state') return stateOf(dir)
  return applyWrite(dir, request.method, request.file, request.body)
}

/**
 * Open a path in the repo (an entry of a `code` list) in the editor, with the cursor on `line` when there is one: in the panel's own group, or beside
 * the panel with `side`, as the Explorer's Open and Open to the Side do. A folder is shown in the Explorer.
 */
async function openPath(dir: string, { path, line, side }: OpenTarget): Promise<void> {
  const file = repoFile(repoOf(dir), path)
  if (!file) return void vscode.window.showWarningMessage(`Flowy: "${path}" is not a path inside the repo.`)
  const uri = vscode.Uri.file(file)
  let type: vscode.FileType
  try {
    type = (await vscode.workspace.fs.stat(uri)).type
  } catch {
    return void vscode.window.showWarningMessage(`Flowy: ${path} doesn't exist.`)
  }
  if (type & vscode.FileType.Directory) await vscode.commands.executeCommand('revealInExplorer', uri)
  else {
    const at = line === undefined ? {} : { selection: new vscode.Range(line - 1, 0, line - 1, 0) }
    await vscode.commands.executeCommand('vscode.open', uri, { viewColumn: side ? vscode.ViewColumn.Beside : vscode.ViewColumn.Active, ...at })
  }
}

/**
 * What a right-click on a path in a panel hands a command: the folder the panel shows and the path, as the page put them on the row
 * (`data-vscode-context`, see ui/src/Source.tsx). Undefined for anything else, or a folder no panel shows.
 */
function clicked(context: unknown): { dir: string; target: OpenTarget } | undefined {
  if (typeof context !== 'object' || context === null) return undefined
  const { webviewSection, folder, path, line } = context as Record<string, unknown>
  if (webviewSection !== 'codePath' || typeof folder !== 'string' || !open.has(folder) || typeof path !== 'string' || path === '') return undefined
  return { dir: folder, target: { path, ...(typeof line === 'number' && Number.isInteger(line) && line >= 1 ? { line } : {}) } }
}

/** The Open and Open to the Side items of the menu a right-click on a path in a panel opens. */
export const openCodeCommand = (context: unknown, side: boolean): Promise<void> => {
  const found = clicked(context)
  return found ? openPath(found.dir, { ...found.target, ...(side ? { side } : {}) }) : Promise.resolve()
}

/** The built canvas the extension carries, or undefined, after saying what to do, when it isn't there. */
async function loadCanvas(context: vscode.ExtensionContext): Promise<{ media: vscode.Uri; index: string } | undefined> {
  const media = vscode.Uri.joinPath(context.extensionUri, 'media')
  try {
    return { media, index: await readFile(join(media.fsPath, 'index.html'), 'utf8') }
  } catch {
    void vscode.window.showErrorMessage("Flowy: the canvas isn't in the extension. Run npm run build:vscode in the flowy-docs repo.")
    return undefined
  }
}

const titleOf = (dir: string) => `Flowy: ${basename(dirname(dir))}`

/** Fill `panel` with the canvas for the folder `dir`, and keep it talking to the folder until it closes. */
function attach(panel: vscode.WebviewPanel, dir: string, canvas: { media: vscode.Uri; index: string }): Docs {
  panel.webview.html = webviewPage(canvas.index, {
    assetRoot: panel.webview.asWebviewUri(canvas.media).toString(),
    cspSource: panel.webview.cspSource,
    nonce: randomBytes(16).toString('hex'),
    folder: dir,
  })

  // The page can only hear a request once it has loaded, and its first request is the State, so that marks it ready.
  let ready = false
  let disposed = false
  const waiting: Target[] = []
  const post = (message: unknown) => {
    if (disposed) return Promise.resolve(false)
    return Promise.resolve(panel.webview.postMessage(message)).catch(() => false)
  }
  const send = (target: Target) => void post(revealMessage(target))
  const docs: Docs = { reveal: target => (ready ? send(target) : void waiting.push(target)) }
  open.set(dir, { panel, docs })

  // What the canvas asks of the editor: the folder's State, a write (its edits), a path to open, a web address to open, and text to copy (its Mermaid button).
  panel.webview.onDidReceiveMessage(async (message: unknown) => {
    const text = textToCopy(message)
    if (text !== undefined) return void vscode.env.clipboard.writeText(text).then(undefined, () => vscode.window.showWarningMessage("Flowy Docs couldn't copy: the clipboard isn't available. Try again."))
    const target = openTarget(message)
    if (target !== undefined) return void openPath(dir, target)
    const url = urlToOpen(message)
    if (url !== undefined) return void vscode.env.openExternal(vscode.Uri.parse(url))
    const asked = requestOf(message)
    if (!asked) return
    let reply: ReturnType<typeof responseMessage>
    try {
      reply = responseMessage(asked.id, { value: await answer(dir, asked.request) })
    } catch (e) {
      // Not a refused write (that is an answer with its own status) but something the disk or the editor did: the page shows the message.
      reply = responseMessage(asked.id, { error: e instanceof Error ? e.message : String(e) })
    }
    if (disposed) return
    await post(reply)
    if (!disposed && asked.request.op === 'state' && !ready) {
      ready = true
      waiting.splice(0).forEach(send)
    }
  })

  // Every save, from this editor, the app, the canvas or an AI, tells the canvas to read the folder again. A burst of events is one.
  const watcher = vscode.workspace.createFileSystemWatcher(new vscode.RelativePattern(dir, '**'))
  let timer: ReturnType<typeof setTimeout> | undefined
  const changed = (file: vscode.Uri) => {
    if (file.fsPath.endsWith('.tmp')) return // saveFile's temp files; the rename that follows is reported on its own
    clearTimeout(timer)
    timer = setTimeout(() => void post(changedMessage()), 100)
  }
  watcher.onDidChange(changed)
  watcher.onDidCreate(changed)
  watcher.onDidDelete(changed)
  panel.onDidDispose(() => {
    disposed = true
    clearTimeout(timer)
    watcher.dispose()
    if (open.get(dir)?.panel === panel) open.delete(dir)
  })
  return docs
}

/** Show the folder `dir` in a panel: the one that is already open for it, or a new one. */
export async function openDocs(context: vscode.ExtensionContext, dir: string): Promise<Docs | undefined> {
  const shown = open.get(dir)
  if (shown) {
    shown.panel.reveal()
    return shown.docs
  }
  const canvas = await loadCanvas(context)
  if (!canvas) return undefined
  // The canvas keeps its place (view, flow, selection, undo) in the page, so a hidden panel is kept alive rather than rebuilt.
  const panel = vscode.window.createWebviewPanel(VIEW_TYPE, titleOf(dir), vscode.ViewColumn.Active, {
    enableScripts: true,
    retainContextWhenHidden: true,
    localResourceRoots: [canvas.media],
  })
  return attach(panel, dir, canvas)
}

/** Take a panel VS Code brings back after a restart, which shows the folder `dir`. The page restores where the reader was from its own saved state. */
export async function restoreDocs(context: vscode.ExtensionContext, panel: vscode.WebviewPanel, dir: string): Promise<void> {
  const canvas = await loadCanvas(context)
  if (!canvas || open.has(dir)) return panel.dispose() // the same folder is already open in another panel
  panel.webview.options = { enableScripts: true, localResourceRoots: [canvas.media] }
  panel.title = titleOf(dir)
  attach(panel, dir, canvas)
}

/** Close every panel, when the extension goes. */
export function closeAll(): void {
  for (const { panel } of [...open.values()]) panel.dispose()
}
