# Construiește BookDownloader.exe și installerul (Inno Setup).
# Folosire:  powershell -ExecutionPolicy Bypass -File build.ps1
#   -Stage exe        doar BookDownloader.exe (în dist\app)
#   -Stage installer  doar installerul, din dist\app existent (pe GitHub Actions: după semnarea exe-ului)
param([ValidateSet("all", "exe", "installer")][string]$Stage = "all")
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

# Semnătura digitală (opțională). Fără ea, Windows SmartScreen avertizează la prima instalare („Windows a protejat computerul”).
# Cu un certificat de semnare a codului instalat în Windows, setează amprenta lui (thumbprint) înainte de build:
#     $env:BD_SIGN_THUMBPRINT = "ABCDEF0123..."
# sau, pentru un fișier .pfx:   $env:BD_SIGN_PFX = "C:\cale\cert.pfx";  $env:BD_SIGN_PASSWORD = "..."
function Sign-File([string]$path) {
    if (-not $env:BD_SIGN_THUMBPRINT -and -not $env:BD_SIGN_PFX) { return }
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
                Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { Write-Warning "signtool.exe lipsește (Windows SDK): fișierul rămâne nesemnat."; return }
    $sargs = @("sign", "/fd", "sha256", "/tr", "http://timestamp.digicert.com", "/td", "sha256", "/d", "Book Downloader")
    if ($env:BD_SIGN_THUMBPRINT) { $sargs += @("/sha1", $env:BD_SIGN_THUMBPRINT) }
    else { $sargs += @("/f", $env:BD_SIGN_PFX); if ($env:BD_SIGN_PASSWORD) { $sargs += @("/p", $env:BD_SIGN_PASSWORD) } }
    & $signtool.FullName @sargs $path
    if ($LASTEXITCODE -ne 0) { throw "Semnarea a eșuat: $path" }
    Write-Host "Semnat: $path"
}

if ($Stage -ne "installer") {
# 1. iconița
$ico = Join-Path $root "assets\app.ico"
if (-not (Test-Path $ico) -or -not (Test-Path (Join-Path $root "assets\wizard-small.png"))) { & (Join-Path $root "tools\make-icon.ps1") -Out $ico }

# 2. compilare cu compilatorul C# inclus în .NET Framework 4.x (fără alte instalări)
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
$exe = Join-Path $app "BookDownloader.exe"
$sources = Get-ChildItem (Join-Path $root "src") -Filter *.cs | ForEach-Object { $_.FullName }
$cscArgs = @(
    "/nologo", "/target:winexe", "/platform:anycpu", "/optimize+", "/codepage:65001", "/utf8output",
    "/out:$exe",
    "/win32icon:$ico",
    "/win32manifest:$(Join-Path $root 'assets\app.manifest')",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll",
    "/r:System.Net.Http.dll", "/r:System.Web.Extensions.dll"
) + $sources
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Compilarea a eșuat." }
Sign-File $exe
Copy-Item (Join-Path $root "assets\app.config") (Join-Path $app "BookDownloader.exe.config") -Force
Copy-Item (Join-Path $root "LICENSE.txt") $app -Force
Copy-Item (Join-Path $root "THIRD-PARTY-NOTICES.txt") $app -Force
Write-Host "EXE: $exe"
}
if ($Stage -eq "exe") { return }
if (-not (Test-Path (Join-Path $app "BookDownloader.exe"))) { throw "Lipsește dist\app\BookDownloader.exe: rulează întâi -Stage exe." }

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
Sign-File (Join-Path $dist "BookDownloader-Setup-$version.exe")
Write-Host "INSTALLER: $(Join-Path $dist "BookDownloader-Setup-$version.exe")"
