param(
    [string]$DotNet = 'dotnet',
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts "publish-$Runtime"
$zip = Join-Path $artifacts "Annotate-to-Agent-v1.0.0-$Runtime.zip"

& $DotNet publish (Join-Path $root 'src/AnnotateToAgent') -c Release -r $Runtime --self-contained -o $publish --nologo -p:EnableWindowsTargeting=true
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-Shortcuts.ps1') -Destination $publish
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-ImageReview.ps1') -Destination $publish
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-PenButton.ps1') -Destination $publish
Copy-Item -LiteralPath (Join-Path $root 'INSTALL-SURFACE.md') -Destination $publish
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $publish
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip -Force
Get-FileHash -LiteralPath $zip -Algorithm SHA256 | Format-List Algorithm,Hash,Path
