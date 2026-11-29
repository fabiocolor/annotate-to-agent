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
3. Single-click the top button and say a sentence. Wispr should type it into the note.
4. Tap **Copy** and paste into a T3 composer, or tap **New thread** and check that @bot posts a receipt and starts a thread called "Annotation: …".
