# Map the Surface Pen top button double-click to Annotate-to-Agent (single click is left alone,
# so it can keep toggling Wispr dictation). Backs up the current pen shortcut settings first.
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'Annotate-to-Agent.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Run this from the installed Annotate-to-Agent folder.' }
$root = 'HKCU\Software\Microsoft\Windows\CurrentVersion\ClickNote\UserCustomization'
$backup = Join-Path $env:LOCALAPPDATA "AnnotateToAgent\pen-shortcuts-backup-$(Get-Date -Format yyyyMMddHHmmss).reg"
New-Item -ItemType Directory -Force -Path (Split-Path $backup) | Out-Null
reg export $root $backup /y | Out-Null
$key = "Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\ClickNote\UserCustomization\DoubleClickBelowLock"
New-Item -Path $key -Force | Out-Null
Set-ItemProperty $key -Name Override -Value 18 -Type DWord      # 18 = launch a custom app
Set-ItemProperty $key -Name AppType -Value 1 -Type DWord
Set-ItemProperty $key -Name CustomAppPath -Value $exe -Type String
"Pen double-click now opens Annotate-to-Agent. Previous settings: $backup"
