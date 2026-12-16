# Install Annotate-to-Agent on a Surface or other Windows pen device

1. Build the package on Windows with the .NET 10 SDK by running `scripts\Publish.ps1`. Add `-Runtime win-arm64` for an ARM-based processor. Open **Settings → System → About** and check **System type** if unsure. x64 also covers Intel Surface models. The ZIP is written to `artifacts` and includes the .NET desktop runtime.
2. In File Explorer, choose **Extract All** and put the complete package in a permanent folder such as `%LOCALAPPDATA%\Programs\Annotate-to-Agent`.
3. Open the extracted folder in PowerShell and run the command below. It creates a Start menu shortcut and registers the tray app to start at your next sign-in. Remove `-StartAtSignIn` if you prefer to start the tray app yourself.

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Shortcuts.ps1 -StartAtSignIn
   ```

4. Double-click **Annotate-to-Agent.exe** to start it now. Press **Esc** to cancel the initial capture and leave the app ready in the tray. Use the tray menu's **Exit** command to quit.

### Map the pen

Run `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-PenButton.ps1` from the installed folder. It maps the top-button **double-click** to Annotate-to-Agent and leaves single click alone, so single click can keep its own action, such as dictation. It backs up the previous pen settings to `%LOCALAPPDATA%\AnnotateToAgent`. You can also set the mapping under **Settings → Bluetooth & devices → Pen & Windows Ink → Pen shortcuts**.

### Set up New thread (optional)

**Copy** works without any setup. **New thread** parks the marked image on a storage machine over SSH and then posts a hand-off to @bot:

- Create `%LOCALAPPDATA%\AnnotateToAgent\settings.json` with the SSH host name of your storage machine and the inbox folder on it:

  ```json
  { "host": "storage-host", "inbox": "/home/user/.local/share/annotate-to-agent/inbox" }
  ```

- The pen device's OpenSSH key must reach that host in batch mode, with the host key already trusted.
- The inbox folder must exist on the storage host (mode 700).
- The @bot webhook address and authorisation must be in `%USERPROFILE%\.config\grokbot\webhook.env`, as `GROKBOT_WEBHOOK_URL` and `GROKBOT_WEBHOOK_AUTH`. Never print or share this file.
- @bot needs to understand the `annotation` hand-off. See [docs/bot-intake-annotation.md](docs/bot-intake-annotation.md).
- To send to Dots instead of, or as well as, @bot, add `"agents": ["bot", "dots"]` to `settings.json` and follow [docs/agent-inbox.md](docs/agent-inbox.md). The storage host must then be the machine that runs T3 Code.

### Quick check

1. Double-click the pen's top button. The screen should freeze with the toolbar at the top.
2. Draw a red circle, then press and hold the pen still nearby. A note numbered 1 should open with a dashed line to the circle.
3. Dictate or type a sentence into the note. A quick tap leaves nothing; hold still for just over half a second to place a note.
4. Tap **Copy** and paste into an agent, or tap **New thread** and check that @bot posts a receipt and starts a thread called "Annotation: …".

## Update from another machine

`scripts/deploy-surface.sh` builds the app on Linux, runs the tests on the Windows pen device over SSH, installs it and restarts the tray app. Set `SURFACE_HOST` to the SSH name of the pen device.

- It runs the tests in the signed-in desktop session through a one-shot scheduled task, because SSH cannot see desktop windows. The default run is a bot dry run, so nothing is sent.
- It deletes the exports the tests made, and refuses to replace anything while an annotation, or the **Recover annotation** prompt, is open.
- `--offline` installs after the editor tests and skips the clipboard and delivery tests. `--test` stops after the tests. `--live` sends one real annotation and creates a thread, so use it only when that is wanted.
- For a fresh device, run the deploy script, then run `Install-Shortcuts.ps1 -StartAtSignIn` and `Install-PenButton.ps1` on the device. `Install-ImageReview.ps1` optionally adds shortcuts for reviewing a project image stored on another machine.

Pen mapping detail: top-button double-click sets `DoubleClickBelowLock` (Override 18, AppType 1, CustomAppPath). Backups are `%LOCALAPPDATA%\AnnotateToAgent\pen-shortcuts-backup-*.reg`.
