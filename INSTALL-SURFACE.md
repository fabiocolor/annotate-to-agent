# Install Annotate-to-Agent on Surface

1. Open **Settings → System → About** and check **System type**. Download `Annotate-to-Agent-v1.0.0-win-arm64.zip` for an ARM-based processor. Download `Annotate-to-Agent-v1.0.0-win-x64.zip` for an x64-based processor, including the Intel Surface Pro 7+ (JIMINSFP7).
2. In File Explorer, choose **Extract All** and put the complete package in a permanent folder such as `%LOCALAPPDATA%\Programs\Annotate-to-Agent`. The ZIP includes the .NET desktop runtime.
3. Open the extracted folder in PowerShell and run the command below. It creates a Start menu shortcut and registers the tray app to start at your next sign-in. Remove `-StartAtSignIn` if you prefer to start the tray app yourself.

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Shortcuts.ps1 -StartAtSignIn
   ```

4. Double-click **Annotate-to-Agent.exe** to start it now. Press **Esc** to cancel the initial capture and leave the app ready in the tray. Use the tray menu’s **Exit** command to quit.

### Map the Surface Pen

Run `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-PenButton.ps1` from the installed folder. It maps the top-button **double-click** to Annotate-to-Agent and leaves single click alone (on JIMINSFP7, single click toggles Wispr dictation). It backs up the previous pen settings to `%LOCALAPPDATA%\AnnotateToAgent`.

### Quick check

1. Double-click the pen's top button. The screen should freeze with the toolbar at the top.
2. Draw a red circle, then press and hold the pen still nearby. A note numbered 1 should open with a dashed line to the circle.
3. Single-click the top button and say a sentence. Wispr should type it into the note. (A quick tap leaves nothing; hold still for just over half a second to place a note.)
4. Tap **Copy** and paste into a T3 composer, or tap **New thread** and check that @bot posts a receipt and starts a thread called "Annotation: …".

## Google Drive upload

Install [rclone for Windows](https://rclone.org/install/) to `%LOCALAPPDATA%\AnnotateToAgent\rclone.exe` or put it on the tray user's `PATH`. From the rclone executable directory, configure the `annotate-drive` remote for Fabio's Google Drive. The `drive.file` scope lets rclone access files it creates.

```powershell
.\rclone.exe config create annotate-drive drive scope drive.file
```

Complete Google's authorization in the browser. Leave rclone credentials in its user configuration. The app copies each PNG into `Annotate-to-Agent` under the remote root and shares each uploaded file by link. Anyone with that file's link can download it. Existing outbox exports will use this remote on their next retry.

## Reinstall or update from JIMINU (agents)

This setup is Fabio's own (Surface Pen + Wispr Flow + T3 Bot). The repo is private on purpose; don't publish it or move its bot routine text into the public grokbot-at-bot templates.

- **Update the installed app:** run `scripts/deploy-surface.sh` from the repo on JIMINU (`~/Projects/annotate-to-agent`). It checks for the Drive remote, builds, runs the tests in Fabio's desktop session (bot dry run, nothing sent), replaces `%LOCALAPPDATA%\Programs\Annotate-to-Agent` and restarts the tray app. It refuses to replace anything while an annotation is open. `--test` stops after the tests. `--live` sends one real annotation and creates a T3 thread, so use it only when that's wanted.
- **Fresh Surface:** create the folder, run `scripts/deploy-surface.sh`, then on the Surface run `Install-Shortcuts.ps1 -StartAtSignIn` and `Install-PenButton.ps1` from the installed folder. Optional: `Install-ImageReview.ps1` for the AMIA poster shortcut.
- **Prerequisites:**
  - `%USERPROFILE%\.config\grokbot\webhook.env` (same file as the at-bot skill; never print it).
  - Set up the Google Drive remote above. The optional SSH-based image review shortcut uses its own pinned host key.
- **T3 Bot routine:** the `annotation` kind was added to T3 Bot's intake routine on 2026-11-29 from [docs/bot-intake-annotation.md](docs/bot-intake-annotation.md). The bot only changes its routines when Fabio approves it in the T3 Bot chat; a webhook request can ask, but not change it.
- **Pen mapping:** top-button double-click → `DoubleClickBelowLock` (Override 18, AppType 1, CustomAppPath). Single click stays mapped to Wispr Flow. Backups are `%LOCALAPPDATA%\AnnotateToAgent\pen-shortcuts-backup-*.reg`.
