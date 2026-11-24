param([switch]$StartAtSignIn)

$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'Annotate-to-Agent.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw 'Extract the complete portable ZIP before running this script.'
}
$shell = New-Object -ComObject WScript.Shell
function Write-Shortcut($folder, $arguments) {
    $shortcut = $shell.CreateShortcut((Join-Path $folder 'Annotate-to-Agent.lnk'))
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $PSScriptRoot
    $shortcut.Arguments = $arguments
    $shortcut.Save()
}
Write-Shortcut ([Environment]::GetFolderPath('Programs')) ''
if ($StartAtSignIn) {
    Write-Shortcut ([Environment]::GetFolderPath('Startup')) '--resident'
}
Write-Output 'Annotate-to-Agent is available from Start.'
