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
   - **New thread** saves the PNG and a notes JSON file, uploads both over SSH to JIMINU, and hands them to T3 Bot (@bot), which starts a new T3 thread in the OBSIDIAN project with the notes and the image path.
   - **Esc** or **✕** closes. It asks before throwing away unsaved marks.

Every export keeps a local copy in `%LOCALAPPDATA%\AnnotateToAgent\exports\<id>\`.

## New-thread handoff

The Windows app runs `sftp`/`ssh` with the existing OpenSSH config (host `jiminu`, batch mode, a pinned host key). It uploads `<id>.png` and `<id>.json` to `~/.local/share/annotate-to-agent/inbox/` (the JSON is renamed into place last), then runs `~/.local/bin/annotate-new-thread <id> <project>`. That script ([scripts/annotate-new-thread](scripts/annotate-new-thread)) builds the first message and posts a `kind: "annotation"` hand-off to the Grok Bot webhook in `~/.config/grokbot/webhook.env`. T3 Bot's intake routine then creates one thread in that project with Claude Opus 5.5 at medium effort; the routine text is `routines/01-intake-webhook.md` in the grokbot-at-bot repo. You can override the model with `ANNOTATE_PROVIDER`, `ANNOTATE_MODEL` and `ANNOTATE_OPTION`. `ANNOTATE_ROUTE=direct` skips the bot and calls `t3 thread start` on JIMINU. A symlink named `annotate-new-thread-dry-run` prints the payload without sending.

To change the host, inbox, command or project, create `%LOCALAPPDATA%\AnnotateToAgent\settings.json`:

```json
{ "host": "jiminu", "inbox": "/home/fabiocolor/.local/share/annotate-to-agent/inbox",
  "command": "/home/fabiocolor/.local/bin/annotate-new-thread", "project": "/home/fabiocolor/OBSIDIAN" }
```

The notes JSON records each note's number, text, colour, box position and the bounding box of its mark, all in image pixels.

## Review a result image

`Annotate-to-Agent.exe --image "<file>"` opens a local PNG or JPEG in the same editor. `Install-ImageReview.ps1` adds **Open in Annotate - <name>** to the desktop and Start. That shortcut fetches the latest copy of a file over SSH each time, and **Save review** uploads the PNG and JSON to a review folder on that host. It also adds **Send to → Open in Annotate** in File Explorer.

## Install

1. Extract the win-x64 package (self-contained) to `%LOCALAPPDATA%\Programs\Annotate-to-Agent`.
2. `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Shortcuts.ps1 -StartAtSignIn` adds a Start entry and starts the tray app at sign-in.
3. `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-PenButton.ps1` maps the pen's top-button **double-click** to the app. It backs up the previous pen settings, and single click is left alone. You can also set this under **Settings → Bluetooth & devices → Pen & Windows Ink → Pen shortcuts**.
4. On the agent host, install `scripts/annotate-new-thread` to `~/.local/bin/` and create the inbox folder (mode 700).

## Develop and test

From Linux or Windows with the .NET 10 SDK (`-p:EnableWindowsTargeting=true` on Linux):

```sh
dotnet publish src/AnnotateToAgent -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/app
dotnet publish tests/AnnotateToAgent.Tests -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/tests
```

On the Windows desktop, run `AnnotateToAgent.Tests.exe [--clipboard] [--handoff <remote command>] [--note "<text>"]`. It covers native screen capture, a mark plus a linked note, a standalone note, the WYSIWYG PNG export, clipboard formats (the previous clipboard is restored afterwards) and the SSH handoff. Use `--handoff /home/fabiocolor/.local/bin/annotate-new-thread-dry-run` to test without creating a thread.

### Verified on JIMINSFP7 (2026-11-28)

- The test suite passed in the signed-in desktop session: 2052×1368 capture, linked and standalone notes, export pixels, clipboard and a dry-run handoff.
- The live handoff started a T3 thread on JIMINU, and that agent opened the uploaded image path and replied.
- Launching the exe as the pen shortcut does froze the screen and opened the toolbar in the foreground.
- Still needs a hand on the device: the physical pen double-click, press-and-hold timing, and Wispr typing into a note.
