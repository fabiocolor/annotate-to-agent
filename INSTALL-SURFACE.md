# Install Annotate-to-Agent on Surface

1. Open **Settings → System → About** and check **System type**. Download `Annotate-to-Agent-v1.0.0-win-arm64.zip` for an ARM-based processor. Download `Annotate-to-Agent-v1.0.0-win-x64.zip` for an x64-based processor, including the Intel Surface Pro 7+ (JIMINSFP7).
2. In File Explorer, choose **Extract All** and put the complete package in a permanent folder such as `%LOCALAPPDATA%\Programs\Annotate-to-Agent`. The ZIP includes the .NET desktop runtime.
3. Open the extracted folder in PowerShell and run the command below. It creates a Start menu shortcut and registers the tray app to start at your next sign-in. Remove `-StartAtSignIn` if you prefer to start the tray app yourself.

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Shortcuts.ps1 -StartAtSignIn
   ```

4. Double-click **Annotate-to-Agent.exe** to start it now. Press **Esc** to cancel the initial capture and leave the app ready in the tray. Use the tray menu’s **Exit** command to quit.

### Map the Surface Pen

1. If needed, pair the pen under **Settings → Bluetooth & devices → Add device**. On compatible Surface Pens, hold the top button until the LED flashes.
2. Open **Settings → Bluetooth & devices → Pen & Windows Ink**. Under **Pen shortcuts**, choose a top-button action such as **Press and hold** or **Double-click** if your pen offers it.
3. Choose **Open an app** and select **Annotate-to-Agent** from the list, or choose **Launch a classic app** and browse to the extracted `Annotate-to-Agent.exe`. Use an action you can reassign. If Windows offers no app action for the pen, use **Ctrl+Shift+F12** or double-click the tray icon.

[Microsoft Surface Pen instructions](https://support.microsoft.com/en-au/surface/accessories/pen/how-to-use-your-surface-pen)

### Run a quick self-test

1. Show a window or page you can safely capture. With the app in the tray, press **Ctrl+Shift+F12**. The screen should freeze and dim. Press **Esc**, then try your mapped pen button. Drag a small rectangle and confirm the editor shows the region you selected.
2. Draw one light stroke and one firm stroke with the pen. The firm stroke should be wider. Use **Undo ink** to remove it, then use the inverted eraser on a compatible pen or choose **Erase**. Confirm **Undo ink** restores the erased stroke.
3. With Wispr Flow running and signed in, tap **Message** so you can see the caret. Hold **Ctrl+Win** (or your configured push-to-talk shortcut), say “Check the edge of this frame,” then release both keys. Check that the text appears in **Message**. Open the Flow tray icon’s **Shortcuts** menu if you need to check your binding.
4. Close the editor and discard the test draft. The self-test requires no T3 connection and sends nothing.

[Wispr Flow dictation instructions](https://docs.wisprflow.ai/articles/6409258247-starting-your-first-dictation)
