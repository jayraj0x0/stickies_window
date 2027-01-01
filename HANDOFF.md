# Stickies_Window — handoff notes

For whoever continues this project. Last updated 2026-11-30.

## What it is

A macOS-Stickies-style sticky note app for Windows. C# WinForms on .NET Framework 4.8, one small `.exe`.
Original by Bella (BellaCYC); big rebuild by Jayraj Nakum (jayraj0x0); later features added with Claude.

- Repo: https://github.com/BellaCYC/stickies_window (Jayraj's own fork: https://github.com/jayraj0x0/stickies_window)
- Build: double-click `build.bat`. It closes any running copy, then compiles `src\*.cs` with the `csc.exe` that ships
  with Windows. **Only C# 5 syntax works** (no `$"..."`, no `?.`, no `=>` properties, no `nameof`).
- Notes and settings live in `%AppData%\Stickies_Window\` (`notes.xml`, one `.rtf` per note, `config.xml`, `log.txt`, `error.txt`).

## Files

| File | What's in it |
|---|---|
| `Program.cs` | Startup, single instance, tray, saving, global shortcuts, top-edge trigger for the overview, `NewScreenshotNote` |
| `NoteForm.cs` | The note window, the text box (`NoteText`: custom caret, click/paint hooks, IME `Composing` flag), title bar, scrollbar |
| `NoteMenu.cs` | Right-click menu and all in-note shortcuts (`HandleKey`) |
| `NoteData.cs` | Saved data (`NoteData`, `StoreData`, `AppConfig`), the color palette (Japanese names) |
| `Formatting.cs` | Bold/italic/strike/highlight/task list, the shortcut table (`FormatActions`) |
| `CodeBlocks.cs` | ```` ``` ```` code blocks: start/exit, Ctrl+Shift+K toggle, one universal syntax-coloring rule set (no language label or guessing). Dark per-character background, nothing painted over the text box |
| `CodePadding.cs` | Makes blocks solid rectangles: invisible NBSP padding at the end of every code line (and a full row on empty lines inside a block), kept up to date by a pass that runs after typing stops and on resize; `PasteAsCode` (Ctrl+Shift+V), `CopySafe` (strips padding from the clipboard text), `StripPadding` (used by Save as .txt). Setting: `AppConfig.CodeRectangle` |
| `ImageLinks.cs` | Links on pictures (Ctrl+K, web paste, click to open, hand cursor), `InputBox` |
| `Ink.cs` | Ctrl+Shift+P pen / highlighter overlay (layered window over the text) |
| `Overview.cs` | The glass Notes Overview (layered window + Windows acrylic, custom drawn) |
| `Screenshot.cs` | Alt+Shift+S capture, source detection (`SourceDetector`; UI Automation for browser URLs, inside `#if UIA`) |
| `PasteSource.cs` | Clipboard watcher (`ScreenshotWatcher`): remembers the window a copied picture came from; `NoteForm.PasteWithSource` links the pasted picture and writes title + address under it; `ShotLog` |
| `Fonts.cs` | Settings font/size change applied to existing notes |
| `Saving.cs`, `StickyFile.cs` | Save / Save As / Open, `.sticky` files, start with Windows |
| `SettingsForm.cs` | Settings window |

## Status of the latest requests

| Request | Status |
|---|---|
| Japanese color names, Pink/Blue fix | Done, tested |
| Chinese input | **Fixed and tested** (typed 我 with Bopomofo). Cause: background work (autosave, code coloring, custom caret) touched the text box mid-composition. Now everything waits while `NoteText.Composing` is true. |
| Font size from Settings reaching existing notes | Done, **not tested** |
| Notes overview = the island | Done, tested. StillLife-style: tiny dark tab flush to the top edge -> dark glance pill on hover -> small 96% glass plate (no blur, so corners stay round). Folds on mouse leave / Esc / x / click elsewhere. Right-click hides it; Tray > Show Island. |
| Code block: solid rectangle, empty lines filled, paste as code (CodePadding.cs) | Written, compiles, helper logic tested headlessly. **Needs a real-user test**: padding fits the note width without wrapping, typing/Enter/End/click-past-the-end near padding, copy/cut/paste, Undo, resize, a note with several blocks. Background: the text box does NOT draw paragraph shading, borders or table-cell fill (tested on Windows with a 14-variant test note), so a per-character background plus padding is the only way to get a rectangle without painting over the text |
| Screenshot to note with source | Capture + source detection work (URL was read from Chrome). Pictures are found through the text box's own object list (IRichEditOle). One click opens the link (after the double-click time), double-click edits it, hand cursor on hover. **Needs a real-user test.** |
| Paste a screenshot with its source (PasteSource.cs) | Clipboard listener + foreground tracking were tested on Windows by Jayraj (Brave, Win+Shift+S) in an earlier version that wrapped the picture in a hyperlink; the link now uses the picture-link system (ImageLinks.cs) and the title/address text is added under the picture. **The combined version needs a real-user test.** |
| Pen / highlighter (Ctrl+Shift+P) | Done, tested |
| Image links (Ctrl+K) | Done, tested only through the screenshot path |

## Things to know / known issues

- Code block padding (`CodePadding.cs`) is real text: non-breaking spaces (U+00A0). Never treat U+00A0 as user content inside a code block; strip it with `StripPadding` wherever text leaves the note (done for Copy/Cut and Save as .txt; add it to any new export path). Padding edits are made with Undo suspended; the pass clears the Undo history when the length changes by more than the typed edit (Enter, paste, resize). If a user reports a garbled Undo near a code block, turn `CodeRectangle` off to confirm.

- Two ways to get a screenshot into a note: `Alt+Shift+S` (own overlay, opens a new note) and the normal Windows screenshot + `Ctrl+V` (clipboard watcher in `PasteSource.cs`). Both use `SourceDetector` and the same picture links. The clipboard one remembers a source per clipboard sequence number, so it only attaches to the picture that was really copied (not to later copies). Anything copied inside Stickies_Window itself gets no source.
- `build.bat` builds with `/define:UIA` and the UI Automation libraries (found in `%WINDIR%\Microsoft.NET\assembly\GAC_MSIL`, else the `WPF` folder). If that fails it prints the compiler's errors and builds again without UIA (browser addresses are then never read). Keep UI Automation code inside `#if UIA`.

- **Code blocks are detected by a dark background color** (`IsCodeBackRef`: luminance < 0.06). Don't use a near-black highlight.
- Image links are stored two ways: a fingerprint of the picture data (`StoreData.ImageLinks`) and a per-note backup by picture order (`NoteData.ImageUrls`).
- The island is a layered window drawn by hand (`UpdateLayeredWindow`), polled every 15 ms for the cursor. Acrylic blur is switched off on purpose: it ignores the rounded shape.
- Remote-control testing tools send phantom mouse drags while the screenshot overlay is open; test the screenshot drag by hand.
- Global shortcuts: Alt+Shift+T new note, Alt+` settings, Alt+Shift+F bring to front, Alt+Shift+O overview, Alt+Shift+S screenshot. Only the first three can be changed in Settings.
- When editing files, keep non-ASCII characters out of the `.cs` files (use `\uXXXX` escapes) — the Windows compiler may read files with the system code page.
