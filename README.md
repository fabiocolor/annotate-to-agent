# Annotate-to-Agent

Annotate-to-Agent is a Windows app for drawing on the screen with a pen and sending those marks, with notes, to an agent. It is meant for tablet-like devices used with a pen, such as a Surface or a pen tablet. Support for the iPad is planned but not available yet.

It freezes the screen so you can mark it in colour with the pen. Numbered notes can be added by pen, voice or typing. The marked image can be copied into any agent, or handed to @bot to start a new thread.

For simple pointing and typing, Grok Bot's built-in Point and Chat already covers that. Press its shortcut, point at anything on screen, then ask or start work there. Annotate-to-Agent is for the case where the instruction is drawn.

## Use it

1. **Pull up.** Double-click the pen's top button (or press **Ctrl+Shift+F12**, or double-click the tray icon). The screen under the pen freezes full screen, with a toolbar at the top.
2. **Mark.** Draw with the pen. **Red** means change this, **green** means keep this, and yellow is for anything else. **Erase**, **Undo** and the inverted pen eraser work as usual.
3. **Note.** Press and hold the pen still for just over half a second where the note should go, or tap **＋ Note** and then tap the spot (holding the pen's barrel button while tapping also works). A note box opens there. It is numbered and linked to the mark you drew just before (the last strokes of one colour drawn within about 3 seconds of each other), with a matching badge and a dashed leader line. A quick tap leaves nothing, so stray taps don't add dots or notes. A tap right beside fresh handwriting, like the dot on an i, is kept. Then fill it:
   - **Speak.** Single-click the pen's top button to toggle Wispr Flow, if it is set up that way, which types into the note.
   - **Type**, or tap **✎** to open the touch keyboard with its handwriting panel.
   - Move a note by dragging its grip (⠿⠿⠿ at the top of the box). To move a note from anywhere on it, tap **✋ Move**, then drag the note. The pen goes back to drawing as soon as the note lands. Tapping **✋ Move** again, any colour (including the current one) or **Esc** also returns to drawing. Remove a note with **✕**.
4. **Finish.**
   - **Copy** puts the marked image, with the notes drawn on it, on the clipboard as PNG and bitmap. Paste it into any agent.
   - **New thread** sends the marked image and your notes to @bot, which starts a new thread from them.
   - **Esc** or **✕** closes. It asks before throwing away unsaved marks.

Every export keeps a local copy in `%LOCALAPPDATA%\AnnotateToAgent\exports\<id>\`.

If **New thread** can't finish (for example while offline), the annotation waits on the tablet. The tray app retries it on start, every 3 minutes, after waking from sleep and when a network returns, and shows a notification when it goes. **Send saved annotations now** in the tray menu retries straight away. A retry never makes two threads.

The notes JSON records each note's number, text, colour, box position and the bounding box of its mark, all in image pixels.

## Review a result image

`Annotate-to-Agent.exe --image "<file>"` opens a local PNG or JPEG in the same editor, so a result can be marked and sent back the same way. `Install-ImageReview.ps1` adds a shortcut that fetches the latest copy of a file from another machine over SSH each time. **Save review** uploads the marked PNG and JSON to a review folder on that machine. It also adds **Send to → Open in Annotate** in File Explorer.

## Install

The [v1.0.0 prerelease](https://github.com/fabiocolor/annotate-to-agent/releases/tag/v1.0.0-rc.1) has packages for ARM and x64 Windows.

1. Check **Settings → System → About → System type**, then download `Annotate-to-Agent-v1.0.0-win-arm64.zip` for ARM or `Annotate-to-Agent-v1.0.0-win-x64.zip` for x64.
2. Extract the package (self-contained, the .NET desktop runtime is included) to `%LOCALAPPDATA%\Programs\Annotate-to-Agent`.
3. `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Shortcuts.ps1 -StartAtSignIn` adds a Start entry and starts the tray app at sign-in. Leave out `-StartAtSignIn` to start it yourself.
4. `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-PenButton.ps1` maps the pen's top-button **double-click** to the app. It backs up the previous pen settings, and single click is left alone. You can also set this under **Settings → Bluetooth & devices → Pen & Windows Ink → Pen shortcuts**.

**New thread** needs the @bot webhook configured on the tablet and a storage host the tablet can reach over SSH. More setup detail is in [INSTALL-SURFACE.md](INSTALL-SURFACE.md).

## Develop and test

From Linux or Windows with the .NET 10 SDK (`-p:EnableWindowsTargeting=true` on Linux):

```sh
dotnet publish src/AnnotateToAgent -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/app
dotnet publish tests/AnnotateToAgent.Tests -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/tests
```

On the Windows desktop, run `AnnotateToAgent.Tests.exe [--clipboard] [--bot dry|live] [--note "<text>"]`. It covers native screen capture, a mark plus a linked note, a standalone note, the WYSIWYG PNG export, clipboard formats (the previous clipboard is restored afterwards) and the @bot hand-off. `--bot dry` checks that an unreachable image host keeps the hand-off queued, then parks the image and builds the payload but sends nothing. `scripts/deploy-surface.sh` builds, tests and updates the app on a Surface in one step.

The app was tested on a Surface with a pen on 29 November 2026: pen double-click, marks, press-and-hold notes dictated by voice, then **New thread**, which started a thread that opened the marked image.
