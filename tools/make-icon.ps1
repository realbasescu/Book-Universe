# Desenează iconița aplicației (carte deschisă + insignă de descărcare, varianta închisă la culoare) și o salvează ca .ico
# cu mai multe mărimi, plus imaginea mică a installerului. Desenul e în src\AppIcon.cs, același pe care îl folosește
# aplicația pentru iconița ferestrei, recolorată după temă.
param([string]$Out = (Join-Path $PSScriptRoot "..\assets\app.ico"))
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot "..\src\AppIcon.cs") -ReferencedAssemblies System.Drawing
$ico = [System.IO.Path]::GetFullPath($Out)
$wizard = Join-Path ([System.IO.Path]::GetDirectoryName($ico)) "wizard-small.png"
[BookDownloader.AppIcon]::WriteNeutral($ico, $wizard)
Write-Host "Iconiță scrisă: $ico"
