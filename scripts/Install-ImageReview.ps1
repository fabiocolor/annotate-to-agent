param(
    [Parameter(Mandatory)][string]$Name,
    [Parameter(Mandatory)][string]$SshHost,
    [Parameter(Mandatory)][string]$SourcePath,
    [Parameter(Mandatory)][string]$ReviewFolder
)

$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'Annotate-to-Agent.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw 'Extract the complete portable package before running this script.'
}
if ($Name -match '[<>:"/\\|?*\x00-\x1f]' -or $Name.EndsWith('.') -or $Name.EndsWith(' ')) {
    throw 'The shortcut name must be a valid Windows filename.'
}
$configFolder = Join-Path $env:LOCALAPPDATA 'AnnotateToAgent\projects'
New-Item -Path $configFolder -ItemType Directory -Force | Out-Null
$config = Join-Path $configFolder "$Name.json"
@{
    host = $SshHost
    sourcePath = $SourcePath
    reviewFolder = $ReviewFolder
} | ConvertTo-Json | Set-Content -LiteralPath $config -Encoding UTF8

$shell = New-Object -ComObject WScript.Shell
function Write-Shortcut($folder, $label, $arguments) {
    $shortcut = $shell.CreateShortcut((Join-Path $folder "$label.lnk"))
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $PSScriptRoot
    $shortcut.Arguments = $arguments
    $shortcut.Save()
}

$label = "Open in Annotate - $Name"
Write-Shortcut ([Environment]::GetFolderPath('DesktopDirectory')) $label "--project `"$config`""
Write-Shortcut ([Environment]::GetFolderPath('Programs')) $label "--project `"$config`""
Write-Shortcut ([Environment]::GetFolderPath('SendTo')) 'Open in Annotate' '--image'
