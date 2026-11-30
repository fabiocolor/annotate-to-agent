#!/bin/bash
# Build Annotate-to-Agent on Linux (JIMINU) and deploy it to the Surface (JIMINSFP7) over SSH.
#
#   scripts/deploy-surface.sh            build, test on the Surface (bot dry run), install, restart tray app
#   scripts/deploy-surface.sh --test     build and test only
#   scripts/deploy-surface.sh --live     also send ONE real annotation to @bot (creates a T3 thread)
#
# Needs: .NET 10 SDK (~/.dotnet is fine), `ssh jiminsfp7` with key auth, and Fabio signed in on the
# Surface (the tests and the tray app must run in his desktop session, which SSH cannot see, so they
# run through a one-shot scheduled task with an Interactive logon). It never closes the editor:
# if an annotation is open, it stops before replacing anything.
set -euo pipefail
mode=${1:-install}
repo=$(cd "$(dirname "$0")/.." && pwd)
host=${SURFACE_HOST:-jiminsfp7}
export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
out=$(mktemp -d)
trap 'rm -rf "$out"' EXIT

ps() { # run PowerShell from stdin on the Surface
  local enc; enc=$(iconv -f utf-8 -t utf-16le | base64 -w0)
  ssh -o LogLevel=ERROR -o BatchMode=yes "$host" "powershell -NoProfile -NonInteractive -EncodedCommand $enc" 2>&1 |
    grep -v -e '^#< CLIXML' -e '^<Objs' || true
}
in_session() { # run a command line inside Fabio's desktop session and print its output
  local cmd=$1
  ps <<PS
\$name='Annotate-deploy'; \$log="\$env:LOCALAPPDATA\Temp\annotate-stage\run.log"
Remove-Item \$log -ErrorAction SilentlyContinue
\$a=New-ScheduledTaskAction -Execute 'cmd.exe' -Argument ('/c "' + '$cmd' + ' > "' + \$log + '" 2>&1"')
\$p=New-ScheduledTaskPrincipal -UserId (whoami) -LogonType Interactive
Register-ScheduledTask -TaskName \$name -Action \$a -Principal \$p -Force | Out-Null
Start-ScheduledTask -TaskName \$name; Start-Sleep 2
\$deadline=(Get-Date).AddSeconds(180)
while ((Get-ScheduledTask -TaskName \$name).State -eq 'Running' -and (Get-Date) -lt \$deadline) { Start-Sleep 1 }
\$code=(Get-ScheduledTaskInfo -TaskName \$name).LastTaskResult
Unregister-ScheduledTask -TaskName \$name -Confirm:\$false
Get-Content \$log -ErrorAction SilentlyContinue
"exit: \$code"
PS
}

if [ "$mode" = install ] || [ "$mode" = --live ]; then
  result=$(ps <<'PS'
$rclone="$env:LOCALAPPDATA\AnnotateToAgent\rclone.exe"
if (-not (Test-Path -LiteralPath $rclone)) {
  $rclone=(Get-Command rclone.exe -ErrorAction SilentlyContinue).Source
}
if ($rclone -and (@(& $rclone listremotes 2>$null) -contains 'annotate-drive:')) {
  'Drive remote configured'
}
PS
  )
  grep -q '^Drive remote configured' <<<"$result" || {
    echo "Configure the annotate-drive remote on the Surface first. See INSTALL-SURFACE.md." >&2
    exit 1
  }
fi

echo "== build"
for project in src/AnnotateToAgent tests/AnnotateToAgent.Tests; do
  name=$(basename "$project")
  dotnet publish "$repo/$project" -c Release -r win-x64 --self-contained -p:EnableWindowsTargeting=true \
    --nologo -v quiet -o "$out/$name" >/dev/null
done
cp "$repo"/scripts/Install-*.ps1 "$repo/README.md" "$repo/INSTALL-SURFACE.md" "$out/AnnotateToAgent/"
(cd "$out/AnnotateToAgent" && zip -qr ../app.zip .) && (cd "$out/AnnotateToAgent.Tests" && zip -qr ../tests.zip .)

echo "== upload to $host"
ps <<'PS' >/dev/null
New-Item -ItemType Directory -Force "$env:LOCALAPPDATA\Temp\annotate-stage" | Out-Null
PS
scp -q -o BatchMode=yes "$out/app.zip" "$out/tests.zip" "$host:AppData/Local/Temp/annotate-stage/"
ps <<'PS'
$ProgressPreference='SilentlyContinue'; $s="$env:LOCALAPPDATA\Temp\annotate-stage"
foreach ($n in 'app','tests') { Remove-Item "$s\$n" -Recurse -Force -ErrorAction SilentlyContinue
  Expand-Archive "$s\$n.zip" "$s\$n" -Force }
PS

echo "== test in the desktop session"
args='--clipboard --bot dry --note "Deploy check"'
[ "$mode" = --live ] && args='--bot live --note "Deploy check: open the image and reply with only the background colour and the colour of the drawn mark."'
result=$(in_session "%LOCALAPPDATA%\\Temp\\annotate-stage\\tests\\AnnotateToAgent.Tests.exe $args")
echo "$result"
grep -q '^exit: 0' <<<"$result" || { echo "Tests failed; nothing installed." >&2; exit 1; }

[ "$mode" = --test ] || [ "$mode" = --live ] && { echo "Not installed (mode $mode)."; exit 0; }

echo "== install and restart the tray app"
# The editor check must run in the desktop session (SSH can't see its windows): write a script, run it there.
ps <<'PS' >/dev/null
$f="$env:LOCALAPPDATA\Temp\annotate-stage\swap.ps1"
@'
Add-Type @"
using System; using System.Text; using System.Runtime.InteropServices;
public static class W {
  public delegate bool P(IntPtr h, IntPtr l);
  [DllImport("user32")] static extern bool EnumWindows(P p, IntPtr l);
  [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  public static bool EditorOpen(uint pid) { bool found=false; EnumWindows((h,l)=>{ uint p; GetWindowThreadProcessId(h,out p);
    if (p==pid && IsWindowVisible(h)) { var s=new StringBuilder(64); GetWindowText(h,s,64); if (s.ToString()=="Annotate-to-Agent") found=true; } return true; }, IntPtr.Zero); return found; }
}
"@
$dir="$env:LOCALAPPDATA\Programs\Annotate-to-Agent"
$procs=@(Get-Process Annotate-to-Agent -ErrorAction SilentlyContinue)
foreach ($p in $procs) { if ([W]::EditorOpen([uint32]$p.Id)) { "EDITOR OPEN: not updating. Close the annotation and run again."; exit 3 } }
$procs | Stop-Process -Force; Start-Sleep 1
Copy-Item "$env:LOCALAPPDATA\Temp\annotate-stage\app\*" $dir -Recurse -Force
Start-Process "$dir\Annotate-to-Agent.exe" -ArgumentList '--resident'; Start-Sleep 2
"installed; tray app pid $((Get-Process Annotate-to-Agent).Id)"
'@ | Set-Content $f -Encoding UTF8
PS
result=$(in_session "powershell.exe -NoProfile -ExecutionPolicy Bypass -File %LOCALAPPDATA%\\Temp\\annotate-stage\\swap.ps1")
echo "$result"
grep -q '^exit: 0' <<<"$result" || { echo "Install did not complete." >&2; exit 1; }
