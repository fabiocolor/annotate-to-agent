# Annotate-to-Agent

Free, open-source Windows and macOS app for annotating with a pen on a tablet and sending the marked screen, with notes, to an agent. Built for pen and tablet users, such as a Surface or a pen tablet. iPad support is planned.

It freezes the screen so you can circle, cross out and write on it in colour with the pen. Numbered notes are tied to the marks by pen, voice or typing. The marked image can be pasted into any agent, or handed to @bot to start a new thread.

For plain pointing and typing, Grok Bot's Point and Chat already covers it: press its shortcut, point at anything on screen, then ask or start work there. Annotate-to-Agent is for the case where the instruction is drawn.

## What's in it

- **Full-screen pen overlay.** Double-click the pen's top button, press **Ctrl+Shift+F12** or double-click the tray icon, and the screen under the pen freezes with a toolbar at the top.
- **Colour marks.** **Red** means change this, **green** means keep this, and yellow is for anything else. **Erase**, **Undo** and the inverted pen eraser work as usual.
- **Numbered notes tied to marks.** Each note is linked to the mark drawn just before it, with a matching badge and a dashed leader line.
- **Dictation, typing or handwriting.** Notes can be filled by voice, the keyboard or the touch keyboard's handwriting panel.
- **Copy.** Puts the marked image, with the notes drawn on it, on the clipboard as PNG and bitmap.
- **New thread.** Sends the marked image and the notes to @bot or to Dots, ChatGPT's always-on agent, which starts a new thread from them. If the send can't finish, the annotation waits on the PC and retries by itself, without ever making two threads.
- **Draft recovery.** The editor saves a draft as you work, so an unexpected close never loses the ink and notes.
- **Review a result image.** Opens a local PNG or JPEG in the same editor, so a result can be marked and sent back the same way.

## How to use it

1. **Pull up.** Double-click the pen's top button. The screen freezes full screen.
2. **Mark.** Draw with the pen. Strokes of one colour drawn within about 3 seconds of each other count as one mark.
3. **Note.** Press and hold the pen still for just over half a second where the note should go, or tap **＋ Note** and then tap the spot (holding the pen's barrel button while tapping also works). A note box opens there, numbered and linked to the last mark. A quick tap leaves nothing, so stray taps don't add dots or notes. A tap right beside fresh handwriting, like the dot on an i, is kept. Fill the note by one of these:
   - **Speak.** Single-click the pen's top button to start a dictation tool such as Wispr Flow, if the button is set up that way. It types into the note.
   - **Type**, or tap **✎** to open the touch keyboard with its handwriting panel.
4. **Move notes.** Drag a note by its grip (⠿⠿⠿ at the top of the box). With **✋ Move**, drag a painted mark or grab a note anywhere on its box; strokes linked to the same note move together when you drag the mark. The pen goes back to drawing when you lift it. Tapping **✋ Move** again, any colour (including the current one) or **Esc** also returns to drawing. Remove a note with **✕**.
5. **Finish.** **Copy** puts the marked image, with the notes drawn on it, on the clipboard as PNG and bitmap, ready to paste into any agent. **New thread** sends it to @bot, or to Dots: tap the **@bot** button beside it to switch to **@dots**. **Esc** or **✕** closes, after asking before it throws away unsaved marks.

Every export keeps a local copy in `%LOCALAPPDATA%\AnnotateToAgent\exports\<id>\`. The notes JSON records each note's number, text, colour, box position and the bounding box of its mark, all in image pixels.

The editor saves a local draft as you work. If it closes unexpectedly, reopen it and choose **Yes** at **Recover annotation** to continue with the same ink and notes. **No** starts a new annotation and keeps the draft for later.

If **New thread** can't finish, for example while offline, the annotation waits on the PC. The tray app retries it on start, every 3 minutes, after waking from sleep and when a network returns, and shows a notification when it goes. **Send saved annotations now** in the tray menu retries straight away.

## Review a result image

`Annotate-to-Agent.exe --image "<file>"` opens a local PNG or JPEG in the editor. `Install-ImageReview.ps1` adds a shortcut that fetches the latest copy of a file from another machine over SSH each time. **Save review** uploads the marked PNG and JSON to a review folder on that machine. It also adds **Send to → Open in Annotate** in File Explorer.

On the Mac, **Review image…** in the menu bar menu opens a local PNG or JPEG (so does Finder's **Open With → Annotate-to-Agent**). `mac/install-image-review.sh NAME HOST SOURCE_PATH REVIEW_FOLDER` adds a **Review NAME** item that fetches the latest copy over SSH; **Save review** uploads to the review folder, as on Windows.

## Install

Packages are built from source for now. On Windows with the .NET 10 SDK, run `scripts\Publish.ps1`. Add `-Runtime win-arm64` for an ARM-based PC; the default is x64. It writes a self-contained ZIP to `artifacts`, so the .NET desktop runtime is included.

1. Extract the complete ZIP to a permanent folder such as `%LOCALAPPDATA%\Programs\Annotate-to-Agent`.
2. Run `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Shortcuts.ps1 -StartAtSignIn` from that folder. It adds a Start entry and starts the tray app at sign-in. Leave out `-StartAtSignIn` to start it yourself.
3. Run `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-PenButton.ps1`. It maps the pen's top-button double-click to the app, backs up the previous pen settings and leaves single click alone. The mapping can also be set under **Settings → Bluetooth & devices → Pen & Windows Ink → Pen shortcuts**.

**Copy** works without any further setup. **New thread** needs the @bot webhook configured on the PC and a storage host the PC can reach over SSH. See [INSTALL-SURFACE.md](INSTALL-SURFACE.md) for the full steps and [docs/bot-intake-annotation.md](docs/bot-intake-annotation.md) for what the bot's intake needs to understand. [docs/agent-inbox.md](docs/agent-inbox.md) sets up Dots, including `@dots` in T3 Code threads and the citation relay (`bridge/cite-relay/relay.py`) that sends T3 Code citations to @bot or @dots.

## macOS

`mac/` is a native port for the Mac: a menu bar app with the same freeze, mark, note, **✋ Move**, **Copy**, **New thread** and image review flow, drawn with the mouse, trackpad or a pen tablet. It saves a draft as you work and offers **Recover annotation** the next time you annotate after an unexpected exit, as on Windows. **Control-Option-Command-A** freezes the screen under the pointer. Notes can be typed or dictated (press fn twice). Build and install it with `mac/build-app.sh` (Xcode with Swift 6); it starts at login. Settings live in `~/Library/Application Support/AnnotateToAgent/settings.json`, with the same keys as on Windows. The first capture asks for Screen Recording permission, and so does the first capture after each rebuild, because the app is signed ad hoc. `Annotate-to-Agent --send-test dots --dry` checks the settings and payload without sending, and `--draft-test` checks drafts, Move and image review headlessly.

## Develop and test

From Linux or Windows with the .NET 10 SDK (`-p:EnableWindowsTargeting=true` on Linux):

```sh
dotnet publish src/AnnotateToAgent -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/app
dotnet publish tests/AnnotateToAgent.Tests -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true -o artifacts/tests
```

On the Windows desktop, run `AnnotateToAgent.Tests.exe [--clipboard] [--bot dry|live] [--agent bot|dots] [--note "<text>"]`. It covers native screen capture, mode switches and draft recovery after the process exits, a mark plus a linked note, a standalone note, the PNG export, clipboard formats (the previous clipboard is restored afterwards) and the @bot hand-off. `--bot dry` checks that an unreachable image host keeps the hand-off queued, then parks the image and builds the payload without sending anything. `scripts/deploy-surface.sh` builds, tests and updates the app on a pen device in one step (`--offline` skips the clipboard and delivery tests).

It has been tested on a Surface with a pen: double-click to open, marks, press-and-hold notes dictated by voice, then **New thread**, which started a thread that opened the marked image. ARM64 and other pen hardware are less tested.

## Support

Annotate-to-Agent is free and open source. Developing it is not free, though: inference, AI subscriptions and compute all cost money. If it is useful to you, you can support the work on [Ko-fi](https://ko-fi.com/fabiocolor) or [PayPal](https://paypal.me/fabiocolor). Any help is welcome, and thank you.
