# Compilează modulul și test harness-ul separat MetadataDetector.exe (exclusiv C# 5.0, fără a modifica aplicația principală)
# Folosire: powershell -ExecutionPolicy Bypass -File tools\metadata-detector\build.ps1
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$outExe = Join-Path $root "MetadataDetector.exe"

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "Nu găsesc csc.exe (.NET Framework 4.x)." }

$sources = Get-ChildItem $root -Filter *.cs |
    Where-Object { $_.Name -ne "FirstPages.prototype.cs" } |
    ForEach-Object { $_.FullName }

if (-not $sources -or $sources.Count -eq 0) { throw "Nu există fișiere .cs în $root." }

$cscArgs = @(
    "/nologo", "/target:exe", "/platform:anycpu", "/optimize+", "/codepage:65001", "/utf8output",
    "/out:$outExe",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Net.Http.dll",
    "/r:System.Web.Extensions.dll", "/r:System.IO.Compression.dll",
    "/r:System.Xml.dll", "/r:System.Xml.Linq.dll"
) + $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Compilarea MetadataDetector.exe a eșuat." }
Write-Host "EXE: $outExe"
