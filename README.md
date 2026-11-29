# Annotate-to-Agent

Freeze your Windows screen, mark it with the pen, pin numbered notes to the marks, and either copy the result into any agent or start a new T3 thread from it.

## Use it

1. **Pull up.** Double-click the Surface Pen top button (or press **Ctrl+Shift+F12**, or double-click the tray icon). The screen under the pen freezes full screen, with a toolbar at the top.
2. **Mark.** Draw with the pen. **Red** = change this, **green** = keep this, yellow for anything else. **Erase**, **Undo**, and the inverted pen eraser work as usual.
3. **Note.** Press and hold the pen still for just over half a second where the note should go, or tap **＋ Note** and then tap the spot (holding the pen's barrel button while tapping also works). A note box opens there. It is numbered and linked to the mark you drew just before (the last strokes of one colour drawn within about 3 seconds of each other), with a matching badge and a dashed leader line. A quick tap leaves nothing, so stray taps don't add dots or notes; a tap right beside fresh handwriting, like the dot on an i, is kept. Then fill it:
   - **Speak.** Single-click the pen's top button to toggle Wispr Flow, which types into the note.
   - **Type**, or tap **✎** to open the touch keyboard with its handwriting panel.
   - Drag a note by its header, and remove it with **✕**.
4. **Finish.**
   - **Copy** puts the marked image, with the notes drawn on it, on the clipboard as PNG and bitmap. Paste it into any agent.
   - **New thread** sends your notes straight from the Surface to T3 Bot (@bot), which decides where the thread goes and starts it. A copy of the marked image is parked on JIMINU so whichever machine the bot picks can open it.
   - **Esc** or **✕** closes. It asks before throwing away unsaved marks.

Every export keeps a local copy in `%LOCALAPPDATA%\AnnotateToAgent\exports\<id>\`.

## New-thread handoff

The Surface posts a `kind: "annotation"` hand-off directly to the Grok Bot webhook in `%USERPROFILE%\.config\grokbot\webhook.env`, which it reads as data and never logs. The hand-off carries the first message for the new thread (your numbered notes and where the image is), a title and an export id, so a retry can't make two threads. It names no destination. T3 Bot's intake routine places the thread by its New thread placement rules: a machine or project your notes name, otherwise its default. The routine text is `routines/01-intake-webhook.md` in the grokbot-at-bot repo.

Before sending, the app uploads `<id>.png` and `<id>.json` over SFTP to `~/.local/share/annotate-to-agent/inbox/` on JIMINU (host `jiminu`, batch mode, a pinned host key), and the message gives that `host:path`. JIMINU only stores the file. If it is unreachable, the notes still go to the bot, and the message says the image stayed on the Surface.

To change the image host or folder, create `%LOCALAPPDATA%\AnnotateToAgent\settings.json`:

```json
{ "host": "jiminu", "inbox": "/home/fabiocolor/.local/share/annotate-to-agent/inbox" }
```

The notes JSON records each note's number, text, colour, box position and the bounding box of its mark, all in image pixels.

## Review a result image

`Annotate-to-Agent.exe --image "<file>"` opens a local PNG or JPEG in the same editor. `Install-ImageReview.ps1` adds **Open in Annotate - <name>** to the desktop and Start. That shortcut fetches the latest copy of a file over SSH each time, and **Save review** uploads the PNG and JSON to a review folder on that host. It also adds **Send to → Open in Annotate** in File Explorer.

## Install

1. Extract the win-x64 package (self-contained) to `%LOCALAPPDATA%\Programs\Annotate-to-Agent`.
2. `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Shortcuts.ps1 -StartAtSignIn` adds a Start entry and starts the tray app at sign-in.
3. `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-PenButton.ps1` maps the pen's top-button **double-click** to the app. It backs up the previous pen settings, and single click is left alone. You can also set this under **Settings → Bluetooth & devices → Pen & Windows Ink → Pen shortcuts**.
4. Make sure `%USERPROFILE%\.config\grokbot\webhook.env` exists (the same file the at-bot skill uses), and create the image inbox on the storage host (mode 700).

## Develop and test

From Linux or Windows with the .NET 10 SDK (`-p:EnableWindowsTargeting=true` on Linux):

```sh
dotnet publish src/AnnotateToAgent -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/app
dotnet publish tests/AnnotateToAgent.Tests -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/tests
```

On the Windows desktop, run `AnnotateToAgent.Tests.exe [--clipboard] [--bot dry|live] [--note "<text>"]`. It covers native screen capture, a mark plus a linked note, a standalone note, the WYSIWYG PNG export, clipboard formats (the previous clipboard is restored afterwards) and the @bot hand-off. `--bot dry` uploads the image and builds the payload but sends nothing.

### Verified on JIMINSFP7 (2026-11-28)

- The test suite passed in the signed-in desktop session: 2052×1368 capture, linked and standalone notes, export pixels, clipboard and a dry-run handoff.
- The earlier SSH route started a live T3 thread on JIMINU, and that agent opened the uploaded image. The direct @bot route passed a dry run on the Surface (webhook config, image upload, payload); a live send waits for the updated bot routine.
- Launching the exe as the pen shortcut does froze the screen and opened the toolbar in the foreground.
- Still needs a hand on the device: the physical pen double-click, press-and-hold timing, and Wispr typing into a note.
