# indeCopier

A Windows utility to bulk-extract source code from **Instant Developer Foundation** projects.

Instant Developer Foundation (InDe) is a legacy IDE built in C++ that doesn't provide a native way to export method source code in bulk. indeCopier fills that gap by interacting directly with InDe's TreeView control via Win32 API, letting you copy code from individual methods or scan entire subtrees automatically.

Built to feed InDe source code into AI tools (Claude, ChatGPT, etc.) for analysis, refactoring, and migration assistance.

## Features

- **Manual mode** — Click on any method node in InDe and the code is automatically captured and accumulated
- **Automatic scan** — Select a start and end node, and indeCopier will DFS-traverse the tree, copying every method it finds
- **Smart filtering** — Only copies actual code (procedures, functions, events); skips non-method nodes using icon detection
- **GUID filtering** — InDe copies a GUID to clipboard for non-method nodes; indeCopier detects and ignores these
- **Duplicate detection** — Skips already-captured methods
- **Copy / Save** — Copy all accumulated code to clipboard or save to file
- **Dark theme** — Easy on the eyes during long sessions
- **Always-on-top** — Stays visible while you work in InDe
- **Log panel** — Real-time log of every operation for debugging

## How It Works

indeCopier talks to InDe's `SysTreeView32` control using Win32 API messages — no OCR, no screen scraping, no InDe plugins.

### Manual Mode
1. Press **Manual ON** — cursor changes to crosshair
2. Click on a method in InDe's project tree
3. indeCopier detects the click, reads the node's icon index to verify it's a method, then triggers Ctrl+C
4. Polls the clipboard until real code appears (filtering out GUIDs)
5. Accumulates the code in the main text area

### Automatic Scan
1. Press **Scan**
2. Click on the **start node** in InDe's tree
3. Click on the **end node** (or same node for full subtree)
4. indeCopier performs a depth-first traversal via API:
   - `TVM_EXPAND` to open closed nodes
   - `TVM_GETNEXTITEM` with `TVGN_CHILD`/`TVGN_NEXT` to discover children
   - For each method node: simulates a real mouse click (to trigger InDe's code loading), then Ctrl+C + clipboard polling
5. Results accumulate with separators between methods

### Key Win32 APIs Used
| API | Purpose |
|-----|---------|
| `EnumWindows` / `EnumChildWindows` | Find InDe's TreeView control |
| `TVM_GETNEXTITEM` | Navigate tree structure (child, next, parent) |
| `TVM_GETITEMW` | Read node icon index and text (cross-process) |
| `TVM_SELECTITEM` / `TVM_EXPAND` | Select and expand nodes |
| `TVM_GETITEMRECT` | Get node screen coordinates for click simulation |
| `VirtualAllocEx` / `ReadProcessMemory` | Cross-process memory access for TVITEM structs |
| `mouse_event` / `keybd_event` | Simulate clicks and Ctrl+C |

## Requirements

- **Windows** (tested on Windows 10/11)
- **Instant Developer Foundation** running with a project open
- **.NET Framework 4.7.2** runtime

## Usage

1. Open your project in Instant Developer Foundation
2. Run `indeCopier.exe` (the window docks to the right side of the screen)
3. Choose your mode:
   - **Manual ON**: click on methods one by one
   - **Scan**: click start node, click end node, let it run
4. When done, use **Copy** to copy all code to clipboard, or **Save** to export to a `.txt` file
5. Paste into Claude, ChatGPT, or any AI tool for analysis

## Building from Source

```
git clone https://github.com/user/indeCopier.git
cd indeCopier
msbuild indeCopier.sln /p:Configuration=Release
```

Or open `indeCopier.sln` in Visual Studio 2019+ and build.

Output: `indeCopier\bin\Release\indeCopier.exe` (single file, no dependencies beyond .NET Framework).

## Project Structure

```
indeCopier/
  MainForm.cs    # All application logic (UI, Win32 interop, scan engine)
  Program.cs     # Entry point
  app.manifest   # UAC manifest
```

## Limitations

- Only works with Instant Developer Foundation's native TreeView (SysTreeView32)
- Requires InDe to be running and a project to be open
- During automatic scan, the mouse cursor is used to click on tree nodes — don't move the mouse while scanning
- Code extraction relies on InDe's Ctrl+C behavior (clipboard)

## License

MIT
