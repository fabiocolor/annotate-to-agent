#!/bin/bash
# Build Annotate-to-Agent on Linux and deploy it to a Windows pen device (such as a Surface) over SSH.
#
#   scripts/deploy-surface.sh            build, test on the Surface (bot dry run), install, restart tray app
#   scripts/deploy-surface.sh --offline  build, test the editor, install without clipboard or delivery tests
#   scripts/deploy-surface.sh --test     build and test only
#   scripts/deploy-surface.sh --live     also send ONE real annotation to @bot (creates a T3 thread)
#
# Needs: .NET 10 SDK (~/.dotnet is fine), `ssh "$SURFACE_HOST"` with key auth, and the user signed in on the
# pen device (the tests and the tray app must run in that desktop session, which SSH cannot see, so they
# run through a one-shot scheduled task with an Interactive logon). It never closes the editor:
# if an annotation is open, it stops before replacing anything.
set -euo pipefail
mode=${1:-install}
repo=$(cd "$(dirname "$0")/.." && pwd)
host=${SURFACE_HOST:?Set SURFACE_HOST to the SSH name of the Windows pen device}
export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
out=$(mktemp -d)
trap 'rm -rf "$out"' EXIT

ps() { # run PowerShell from stdin on the Surface
  local enc; enc=$(iconv -f utf-8 -t utf-16le | base64 -w0)
  ssh -o LogLevel=ERROR -o BatchMode=yes "$host" "powershell -NoProfile -NonInteractive -EncodedCommand $enc" 2>&1 |
    grep -v -e '^#< CLIXML' -e '^<Objs' || true
}
in_session() { # run a command line inside the signed-in desktop session and print its output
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
[ "$mode" = --offline ] && args=''
[ "$mode" = --live ] && args='--bot live --note "Deploy check: open the image and reply with only the background colour and the colour of the drawn mark."'
result=$(in_session "%LOCALAPPDATA%\\Temp\\annotate-stage\\tests\\AnnotateToAgent.Tests.exe $args")
echo "$result"
grep -q '^exit: 0' <<<"$result" || { echo "Tests failed; nothing installed." >&2; exit 1; }

# Test runs leave exports behind. A dry run's is parked but unsent, and the tray app would send it
# for real, so delete every export the tests made.
if [ "$mode" != --offline ]; then
  removed=$(ps <<'PS'
$cutoff=(Get-Date).AddMinutes(-10)
Get-ChildItem "$env:LOCALAPPDATA\AnnotateToAgent\exports" -Directory -ErrorAction SilentlyContinue |
  Where-Object { $_.CreationTime -gt $cutoff -and (Get-Content (Join-Path $_.FullName "$($_.Name).json") -Raw -ErrorAction SilentlyContinue) -match 'Deploy check|Make this title larger' } |
  ForEach-Object { Remove-Item $_.FullName -Recurse -Force; "removed test export $($_.Name)" }
PS
)
  echo "$removed"
  # Their parked images in this machine's inbox go too; skip in live mode, where a real thread links to it.
  if [ "$mode" != --live ]; then
    for id in $(grep -o '[0-9a-f]\{32\}' <<<"$removed"); do
      rm -f "$HOME/.local/share/annotate-to-agent/inbox/$id".{png,json}
    done
  fi
fi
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
    if (p==pid && IsWindowVisible(h)) {
      var s=new StringBuilder(64); GetWindowText(h,s,64); var title=s.ToString();
      if (title.StartsWith("Annotate-to-Agent", StringComparison.Ordinal) || title=="Recover annotation") found=true;
    } return true; }, IntPtr.Zero); return found; }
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
