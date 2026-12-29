# Construiește BookDownloader.exe și installerul (Inno Setup).
# Folosire:  powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$dist = Join-Path $root "dist"
$app = Join-Path $dist "app"
New-Item -ItemType Directory -Force $app | Out-Null

# 0. versiunea: un singur loc, AssemblyVersion din src\Program.cs (o folosesc și installerul și release.ps1)
$programCs = Get-Content (Join-Path $root "src\Program.cs") -Raw -Encoding UTF8
if ($programCs -notmatch 'AssemblyVersion\("(\d+)\.(\d+)\.(\d+)') { throw "Nu găsesc AssemblyVersion în src\Program.cs." }
$version = "$($Matches[1]).$($Matches[2]).$($Matches[3])"
Write-Host "Versiune: $version"

# 1. iconița
$ico = Join-Path $root "assets\app.ico"
if (-not (Test-Path $ico) -or -not (Test-Path (Join-Path $root "assets\wizard-small.png"))) { & (Join-Path $root "tools\make-icon.ps1") -Out $ico }

# 2. compilare cu compilatorul C# inclus în .NET Framework 4.x (fără alte instalări)
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
$exe = Join-Path $app "BookDownloader.exe"
$sources = Get-ChildItem (Join-Path $root "src") -Filter *.cs | ForEach-Object { $_.FullName }
# harta (pagina Hartă): WebView2 (Microsoft, din NuGet Microsoft.Web.WebView2) + Leaflet + MapLibre, pagina și instantaneul OpenStreetMap, ca resurse în exe
$wv2 = Join-Path $root "lib\WebView2"
$mapAssets = @("map.html", "leaflet.js", "leaflet.css", "maplibre-gl.js", "maplibre-gl.css", "leaflet-maplibre-gl.js", "bookshops-osm.json")
# panoul „Partajare” din Windows (WinShare.cs): descrierile WinRT aflate în orice Windows 10/11 și puntea lor din .NET Framework
$fw = Split-Path $csc
$winmd = Join-Path $env:WINDIR "System32\WinMetadata"
$winrt = @("Windows.ApplicationModel.winmd", "Windows.Foundation.winmd", "Windows.Storage.winmd") | ForEach-Object { "/r:$(Join-Path $winmd $_)" }
$winrt += @("System.Runtime.dll", "System.Runtime.InteropServices.WindowsRuntime.dll", "System.Runtime.WindowsRuntime.dll") | ForEach-Object { "/r:$(Join-Path $fw $_)" }
$cscArgs = @(
    "/nologo", "/target:winexe", "/platform:anycpu", "/optimize+", "/codepage:65001", "/utf8output",
    "/out:$exe",
    "/win32icon:$ico",
    "/win32manifest:$(Join-Path $root 'assets\app.manifest')",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll",
    "/r:System.Net.Http.dll", "/r:System.Web.Extensions.dll",
    "/r:System.IO.Compression.dll", "/r:System.Xml.dll", "/r:System.Xml.Linq.dll", "/r:System.Numerics.dll",
    "/r:$(Join-Path $wv2 'Microsoft.Web.WebView2.Core.dll')", "/r:$(Join-Path $wv2 'Microsoft.Web.WebView2.WinForms.dll')"
) + $winrt + ($mapAssets | ForEach-Object { "/resource:$(Join-Path $root "assets\map\$_"),$_" }) + $sources
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Compilarea a eșuat." }
Copy-Item (Join-Path $root "assets\app.config") (Join-Path $app "BookDownloader.exe.config") -Force
Copy-Item (Join-Path $root "LICENSE.txt") $app -Force
Copy-Item (Join-Path $root "THIRD-PARTY-NOTICES.txt") $app -Force
Copy-Item (Join-Path $wv2 "Microsoft.Web.WebView2.Core.dll"), (Join-Path $wv2 "Microsoft.Web.WebView2.WinForms.dll") $app -Force
foreach ($arch in "x64", "x86", "arm64") {
    $nd = Join-Path $app "runtimes\win-$arch\native"
    New-Item -ItemType Directory -Force $nd | Out-Null
    Copy-Item (Join-Path $wv2 "runtimes\win-$arch\native\WebView2Loader.dll") $nd -Force
}
Write-Host "EXE: $exe"

# 3. installer
$iscc = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    Write-Warning "Inno Setup 6 nu este instalat: sar peste installer. Instalează-l cu:  winget install JRSoftware.InnoSetup"
    return
}
& $iscc /Q "/DAppVersion=$version" (Join-Path $root "installer\setup.iss")
if ($LASTEXITCODE -ne 0) { throw "Crearea installerului a eșuat." }
Write-Host "INSTALLER: $(Join-Path $dist "BookDownloader-Setup-$version.exe")"
