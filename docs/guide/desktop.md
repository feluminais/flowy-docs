# The desktop app

A native reader and editor of the same folders, with its own renderer and no server. [The canvas](canvas.md), Performance, Failures and Compare hold here too, with the same words and keys, except:

- Address: none.
- A run's tag: no Undo, as in the browser.
- Player: the speed and Hide the step last until it closes. Autoplay is kept for the next time, as in the browser.
- Layout: shapes you haven't dragged can sit a little differently. Dragged ones are where `layout.yaml` says.
- A file that can't be read: the last good model stays, with the reason in a banner and editing off.
- Images in descriptions: never fetched, shown as their description in brackets.
- **View › Copy as Mermaid**: what the browser's button copies. **View › Save Picture…**: a PNG of the diagram at twice its size on screen, with no top bar or panel.
- **File › Reload**: also carries on after the folder was deleted and came back. **Show in Explorer** (Finder on macOS) opens the folder.
- Updates: an installed copy asks GitHub's Releases a few seconds after it starts. **Help › Check for updates automatically** turns that off. **Help › Check for Updates…** asks once, or on macOS opens the download page.

## Links

- Web address: the browser.
- Folder: the file explorer.
- Markdown, text, PDF, common image: the default app.
- Any other file: shown in its folder, never run. The type is the real file's, so a link called `notes.md` that points at a script counts as a script. A folder button beside each file does the same.
- **File › Open Files With** picks your own app for any file in the repo. The choice stays on your computer.
- A repo path is its title as text, with **Open**, a folder button and **GitHub** or **GitLab** beside it.

## Source

- **File › Open Code In** lists the editors found on this computer: VS Code, Cursor, Windsurf, VSCodium, Zed, the JetBrains IDEs, Visual Studio, Sublime Text and Notepad++. A path's button is named for the one picked (the first found until you pick).
- VS Code and its forks, the JetBrains IDEs, Zed and Sublime Text open the project with the file at its line, in the window that already has the project. Visual Studio and Notepad++ open the file alone.
- A folder, or a file on a computer with no editor, has **Show in folder** instead.

## Tabs

![Plum and two of its sketches inside one outline](../images/desktop-tabs.png)

Each model and sketch open in a window has a tab. A model and its sketches sit inside one outline, and each sketch wears its mark.

- **+**, **File › Open Folder**, **File › Open Recent**, a dropped folder and the Model picker: a new tab in this window.
- A sketch: a tab beside its model, whichever window it was opened from. Away from its model it reads `Group orders (sketch of Plum)`.
- **Ctrl+Tab** and **Ctrl+Shift+Tab**: next and previous tab. **Ctrl+W**, the tab's cross or a middle click: close it. Closing a model leaves its sketches open.
- Right-click a tab: **Close**, **Close Others**, **Move to New Window**. A model takes its sketches with it, and a sketch goes alone, so a model and its sketch can sit side by side.
- **File › New Window**: an empty window.
- A tab stays as you left it, and a flow playing pauses when you leave.

The browser has the same row, from two open models on. It has no keys and no **+**: the Model picker adds a tab.

## Opening a model

**File › Open Folder** takes the first that fits: a folder called `flowy`, the `flowy/` inside it, or the folder itself if it holds `model.yaml`. With none, the app says so. Opening never creates files.

- Also: drop a folder on a window, **File › Open Recent**, or `FlowyDocs.exe path\to\repo`. A running app takes the folder.
- **Open with Flowy Docs**: on the right-click menu of a folder and its empty space (under *Show more options* on Windows 11), from the Windows installer until you uninstall.
- A model is open once, and opening it again brings its tab forward. A new window takes the size and maximized state of the last one closed.
- **Help › Open the Demo (Plum)**, or the welcome window's button: the sample in the app, with seven made-up load-test runs. It can't be edited.
