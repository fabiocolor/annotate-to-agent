# Annotate-to-Agent

Freeze your Windows screen, mark it with the pen, pin numbered notes to the marks, and either copy the result into any agent or hand it to T3 Bot (@bot), which starts a new T3 thread from it.

This is Fabio's own setup (Surface Pen, Wispr Flow, T3 Bot) and the repo stays private. Agents reinstalling or updating it: see [INSTALL-SURFACE.md](INSTALL-SURFACE.md#reinstall-or-update-from-jiminu-agents) and the vault note `40_TOOLS/annotate_to_agent/README.md`.

## Use it

1. **Pull up.** Double-click the Surface Pen top button (or press **Ctrl+Shift+F12**, or double-click the tray icon). The screen under the pen freezes full screen, with a toolbar at the top.
2. **Mark.** Draw with the pen. **Red** = change this, **green** = keep this, yellow for anything else. **Erase**, **Undo**, and the inverted pen eraser work as usual.
3. **Note.** Press and hold the pen still for just over half a second where the note should go, or tap **＋ Note** and then tap the spot (holding the pen's barrel button while tapping also works). A note box opens there. It is numbered and linked to the mark you drew just before (the last strokes of one colour drawn within about 3 seconds of each other), with a matching badge and a dashed leader line. A quick tap leaves nothing, so stray taps don't add dots or notes; a tap right beside fresh handwriting, like the dot on an i, is kept. Then fill it:
   - **Speak.** Single-click the pen's top button to toggle Wispr Flow, which types into the note.
   - **Type**, or tap **✎** to open the touch keyboard with its handwriting panel.
   - Move a note by dragging its grip (⠿⠿⠿ at the top of the box). To move a note from anywhere on it, tap **✋ Move**, then drag the note. The pen goes back to drawing as soon as the note lands. Tapping **✋ Move** again, any colour (including the current one) or **Esc** also returns to drawing. Remove a note with **✕**.
4. **Finish.**
   - **Copy** puts the marked image, with the notes drawn on it, on the clipboard as PNG and bitmap. Paste it into any agent.
   - **New thread** sends your notes straight from the Surface to T3 Bot (@bot), which decides where the thread goes and starts it. A copy of the marked image is parked on JIMINU so whichever machine the bot picks can open it.
   - **Esc** or **✕** closes. It asks before throwing away unsaved marks.

Every export keeps a local copy in `%LOCALAPPDATA%\AnnotateToAgent\exports\<id>\`.

## New-thread handoff

The Surface posts a `kind: "annotation"` hand-off directly to the Grok Bot webhook in `%USERPROFILE%\.config\grokbot\webhook.env`, which it reads as data and never logs. The hand-off carries the first message for the new thread (your numbered notes and where the image is), a title and an export id, so a retry can't make two threads. It names no destination. T3 Bot's intake routine places the thread by its New thread placement rules: a machine or project your notes name, otherwise its default. The routine additions this needs are in [docs/bot-intake-annotation.md](docs/bot-intake-annotation.md). They are kept here, not in the public grokbot-at-bot templates.

Delivery has two steps, tracked in `outbox.json` beside each export:

1. Park `<id>.png` and `<id>.json` over SFTP in `~/.local/share/annotate-to-agent/inbox/` on JIMINU (host `jiminu`, batch mode, a pinned host key). JIMINU only stores the file; the message gives its `host:path`.
2. Post the hand-off to @bot.

The bot never receives a hand-off before its image is in place. If either step can't finish (offline, JIMINU down, no answer from the bot), the annotation waits on the Surface. The tray app retries it on start, every 3 minutes, after waking from sleep and when a network returns, and shows a notification when it goes. **Send saved annotations now** in the tray menu retries straight away. The payload is built once, so every retry is identical and the bot's `exportId` dedupe holds. A 4xx refusal from the bot is not retried.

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

To build, test and deploy to the Surface in one step from JIMINU, run `scripts/deploy-surface.sh` (see [INSTALL-SURFACE.md](INSTALL-SURFACE.md#reinstall-or-update-from-jiminu-agents)).

From Linux or Windows with the .NET 10 SDK (`-p:EnableWindowsTargeting=true` on Linux):

```sh
dotnet publish src/AnnotateToAgent -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/app
dotnet publish tests/AnnotateToAgent.Tests -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/tests
```

On the Windows desktop, run `AnnotateToAgent.Tests.exe [--clipboard] [--bot dry|live] [--note "<text>"]`. It covers native screen capture, a mark plus a linked note, a standalone note, the WYSIWYG PNG export, clipboard formats (the previous clipboard is restored afterwards) and the @bot hand-off. `--bot dry` checks that an unreachable image host keeps the hand-off queued, then parks the image and builds the payload but sends nothing.

### Verified on JIMINSFP7 (2026-11-29)

- Fabio's own pen run worked end to end: pen double-click, two marks, two press-and-hold notes dictated with Wispr, each tied to its own mark, then **New thread**. T3 Bot created the thread in OBSIDIAN on JIMINU, and that thread opened the marked image.
- An end-to-end test thread described the test image's colours correctly, so the agent sees the image itself, not just the notes.
- The tests pass in the desktop session through `scripts/deploy-surface.sh`. They cover a 2052×1368 capture, notes tied to marks, export pixels, the clipboard, offline queueing and a bot dry run.
- The bot webhook accepts payloads of at least 3.8 MB, but T3 Bot can't attach images to T3 threads, so the image goes through JIMINU.
