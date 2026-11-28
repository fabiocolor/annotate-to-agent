# Annotate-to-Agent

Freeze a Windows desktop, select a region, draw on it with Windows Ink, and send the marked-up image with a typed or dictated request.

## Install on JIMINSFP7 or another Windows PC

For the complete setup and a two-minute check, see [Install on Surface](INSTALL-SURFACE.md).

1. Extract `Annotate-to-Agent-v1.0.0-win-x64.zip` to a permanent folder you own, such as `%LOCALAPPDATA%\Programs\Annotate-to-Agent`. Use x64 on JIMINSFP7 and other Intel or AMD PCs. Use the `win-arm64` ZIP on ARM64 PCs. Both packages include the .NET desktop runtime.
2. Run `Annotate-to-Agent.exe` to capture immediately. Cancel with **Esc**. The app stays in the tray. Press **Ctrl+Shift+F12** or double-click the tray icon to capture again. Windows snipping shortcuts retain their normal behavior.
3. To put the app in Start and make the hotkey available after sign-in, run the included script from the extracted folder with `powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Shortcuts.ps1 -StartAtSignIn`. Omit `-StartAtSignIn` to create only the Start menu entry. To install the shortcuts without running the script, create a user Start menu shortcut to the executable and an optional shortcut with `--resident` in `shell:startup`.
4. Start T3 Code on the capture machine. Select **Send… → Existing T3 thread → Connect to T3** for first-time setup. The new-thread destination also needs the local secret reader and the bot intake described below.

To stop the app, choose **Exit** from its tray menu. To uninstall, remove your shortcuts and the extracted folder. If you also want to remove saved app data, delete `%LOCALAPPDATA%\AnnotateToAgent` once any pending bot pickup has finished.

### Surface Pen mapping

1. Pair the Surface Pen in **Settings → Bluetooth & devices**. On a compatible Surface Pen, hold the top button for 5–7 seconds until its LED flashes.
2. Open **Settings → Bluetooth & devices → Pen & Windows Ink** on Windows 11, or **Settings → Devices → Pen & Windows Ink** on Windows 10.
3. Under the shortcut button settings, set **Press and hold** to **Open an app**. On Windows versions that offer **Launch a classic app**, use that option to browse to `Annotate-to-Agent.exe`. If the picker lists apps, select **Annotate-to-Agent** after creating the Start shortcut. **Single-click** is also supported if Windows exposes that action for the paired pen. Available actions depend on the pen and Windows build.
4. Trigger the mapping, then drag a region with the pen. In the editor, flip a compatible pen to erase whole strokes, or choose **Erase**. **Undo ink** reverses a stroke or erasure. The **Message** box receives focus on open. Use Wispr Flow's **Ctrl+Win** push-to-talk and let it paste into the box. The app adds no clipboard hooks or clipboard handling.

[Microsoft Surface Pen instructions](https://support.microsoft.com/en-au/surface/accessories/pen/how-to-use-your-surface-pen) · [Windows pen shortcut settings](https://support.microsoft.com/en-gb/windows/hardware/input-devices/use-a-pen-with-windows)

## Review an image file

Open a PNG or JPEG with `Annotate-to-Agent.exe --image "<image path>"`. Draw with the pen,
choose a color, and tap **Message** to dictate through Wispr Flow. **Save review** stores
the marked PNG and notes JSON under `%LOCALAPPDATA%\AnnotateToAgent\reviews`. The JSON
records the source filename, SHA-256 and pixel dimensions.

For a result file updated in place on a private SSH host, run the installer from the
extracted package:

```powershell
.\Install-ImageReview.ps1 -Name 'AMIA poster' -SshHost jiminu `
    -SourcePath '/path/to/poster-preview.png' -ReviewFolder '/path/to/private/reviews'
```

It adds **Open in Annotate - AMIA poster** to the desktop and Start. The shortcut
loads the latest file each time. **Save review** keeps a local copy and uploads the
PNG and JSON using the existing Windows OpenSSH configuration. The destination
folder must already exist, and OpenSSH must be able to connect noninteractively
using a trusted host key. Readers can use the JSON file as the receipt that both
files are ready. Tap **Save review** again to retry a failed upload while the
editor is open. The installer also adds **Send to → Open in Annotate** for individual
local images in File Explorer.

## Send destinations

**Existing T3 thread.** With T3 Code running, the app uses the loopback server port from `T3CODE_HOME\userdata\server-runtime.json` or `%USERPROFILE%\.t3\userdata\server-runtime.json`, with port 3773 as fallback. To use another reachable T3 server, set the per-user `ANNOTATE_T3_URL` to its HTTPS origin and restart the app. The thread picker lists up to 30 recent active threads from that server.

**Connect to T3** registers a public OAuth client against the server. T3's approval page may ask for a one-time MCP connection code from **T3 → Settings → MCP**. Choose **Approval required** for a thread in that mode. T3 requires the connection's approved mode to cover the target thread's mode. The app uses PKCE and a one-time loopback callback on a random port, with no admin or URL reservation. It saves the resulting bearer credential using Windows DPAPI for the current user, scoped to the server origin. Reconnect after expiration. Revoke the session from T3 connections when needed. The app calls `t3_attachment_prepare_upload`, posts the PNG bytes to the same T3 origin, and sends the returned ID with `t3_thread_send_attachments`. T3 0.1.11 accepts PNG attachments up to 10 MiB.

**New thread via T3 Bot.** T3 Code on the capture machine provides the source environment ID. For pickup, that environment must be linked and reachable from the bot, and the bot needs access to the app's screenshot folder under the capture user's Windows profile. Make the existing SOPS/age `secret.exe` or `secret.cmd` available on `PATH`, or set the per-user `ANNOTATE_SECRET_EXE` to its absolute path and restart the app. The command takes `get KEY` and writes just the value to stdout. If the store is reached via a local wrapper, that wrapper must use the same interface. The expected keys are `GROKBOT_WEBHOOK_URL` and `GROKBOT_WEBHOOK_AUTH`. See [the exact webhook schema](docs/webhook-annotation.md) for the intake work T3 Bot needs before this destination can launch a thread.

**Retention and retry.** Annotated PNGs are created when you send. T3 delivery removes the local PNG after confirmation. Bot delivery keeps the local file available for pickup for up to 24 hours. Failed delivery leaves the text and ink in the editor for retry. Local expiry is checked at startup and every minute while the app runs. Keep the editor open to retry a failed send. For a T3 timeout, check the thread before retrying. The bot uses the stable annotation ID to deduplicate an unchanged retry.

## Develop and test

From the repo root with the .NET 10 SDK:

```powershell
dotnet build src/AnnotateToAgent -c Release
dotnet run -c Release --project tests/AnnotateToAgent.Tests -- --clipboard
.\scripts\Publish.ps1
```

Run the clipboard test in a test desktop session. It temporarily pastes a Unicode fixture through the editor's standard WPF paste command, then restores the prior clipboard object. Omit `--clipboard` during other clipboard activity.

### v1 verification on JIMINC

- Passed the per-monitor v2 manifest check and cross-screen pixel crop with synthetic 100% and 150% displays, negative coordinates, and staggered bounds.
- Passed WPF pressure geometry, undo of a stroke and an erasure, and Unicode clipboard paste into the editor. The disconnected desktop prevented a pixel-level ink render check.
- Passed visible HTTP 502 and timeout errors, preservation of the message and PNG, stable retry identity, and expiry cleanup. The test uses a fixture endpoint. The runtime `secret get` call was exercised with a fixture Windows wrapper.
- Passed local T3 OAuth client registration on T3 0.1.11. A fixture exercised OAuth/PKCE with a real loopback callback, DPAPI storage, recent threads, raw PNG upload, and the attachment send call.
- Pending live acceptance on an unlocked mixed-DPI desktop and on JIMINSFP7, which was offline. Also pending live T3 delivery into an approved test thread and bot delivery after the intake update. JIMINC had no `secret` command on PATH.

### Hardware acceptance checklist

- In Windows display settings, set two displays to different scales, such as 100% and 150%. Put the secondary display to the left or above the primary display. Select a region across the seam in either direction. Check the frozen overlays, the seam alignment, and the exported pixel size against the selected region. Repeat with a drag confined to the secondary display.
- On JIMINSFP7, map the top button, capture using the pen, draw at light and heavy pressure, erase with the inverted pen, and undo. Dictate through Wispr Flow with the message box focused.
- Connect an approved MCP client and send a non-sensitive fixture into a test T3 thread. Confirm that the thread shows the message and the attachment. After the bot intake update, repeat through the new-thread destination and verify pickup before expiry.
