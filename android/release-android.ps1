# Publică o versiune nouă a aplicației Android pe GitHub Releases; telefoanele o găsesc și se actualizează singure.
#
# Pași:
#   1. mărește versiunea în android\version.properties: versionName (de ex. 1.0.0 -> 1.1.0) ȘI versionCode (+1)
#   2. scrie ce s-a schimbat într-un fișier text (UTF-8), de ex. android\notes.md
#   3. powershell -ExecutionPolicy Bypass -File android\release-android.ps1 -NotesFile android\notes.md
#      (sau -Notes "text scurt", fără ghilimelele românești „”: PowerShell le ia drept ghilimele)
#
# Scriptul construiește APK-ul semnat cu cheia din android\signing\ (aceeași la fiecare versiune!),
# face commit și push, apoi creează release-ul android-vX.Y.Z cu APK-ul și hash-ul SHA-256.
# Release-ul e marcat „nu cel mai recent”, ca aplicația pentru Windows să-și găsească în continuare versiunile ei.
param(
    [string]$Notes,
    [string]$NotesFile,
    [switch]$NoPush
)
$ErrorActionPreference = "Stop"
$android = $PSScriptRoot
$root = Split-Path $android -Parent
Set-Location $root

if ($NotesFile) { $Notes = [IO.File]::ReadAllText((Resolve-Path $NotesFile), [Text.Encoding]::UTF8).Trim() }
if (-not $Notes) { throw "Dă -NotesFile <fișier> sau -Notes ""ce s-a schimbat""." }

$gh = (Get-Command gh -ErrorAction SilentlyContinue).Source
if (-not $gh) { $gh = "C:\Program Files\GitHub CLI\gh.exe" }
$git = (Get-Command git -ErrorAction SilentlyContinue).Source
if (-not $git) { $git = "C:\Program Files\Git\cmd\git.exe" }
if (-not $env:JAVA_HOME -or -not (Test-Path "$env:JAVA_HOME\bin\java.exe")) { $env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr" }

# versiunea
$props = @{}
Get-Content (Join-Path $android "version.properties") -Encoding UTF8 | Where-Object { $_ -match '^\s*([^#=]+?)\s*=\s*(.*?)\s*$' } | ForEach-Object { $null = $_ -match '^\s*([^#=]+?)\s*=\s*(.*?)\s*$'; $props[$Matches[1]] = $Matches[2] }
$version = $props["versionName"]
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "versionName din version.properties trebuie să fie X.Y.Z (acum: $version)." }
$tag = "android-v$version"

if (-not (Test-Path (Join-Path $android "signing\keystore.properties"))) {
    throw "Lipsește android\signing\keystore.properties (cheia de semnare). Fără aceeași cheie, telefoanele refuză actualizarea."
}

$prevEap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
& $gh release view $tag *> $null
$exists = ($LASTEXITCODE -eq 0)
$ErrorActionPreference = $prevEap
if ($exists) { throw "Release-ul $tag există deja. Mărește versionName și versionCode în android\version.properties." }

# 1. build
Push-Location $android
try {
    & (Join-Path $android "gradlew.bat") clean assembleRelease --console=plain
    if ($LASTEXITCODE -ne 0) { throw "Build-ul a eșuat." }
} finally { Pop-Location }

$built = Join-Path $android "app\build\outputs\apk\release\app-release.apk"
if (-not (Test-Path $built)) { throw "Lipsește $built." }
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { "$env:LOCALAPPDATA\Android\Sdk" }
$bt = Get-ChildItem "$sdk\build-tools" -Directory | Sort-Object { [version]($_.Name -replace '[^\d.].*$', '') } -Descending | Select-Object -First 1
if ($bt) {
    $env:PATH = "$env:JAVA_HOME\bin;$env:PATH"
    # apksigner scrie avertismente Java pe stderr; în PowerShell 5.1 ar apărea ca erori, deși verificarea reușește
    $prevEap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    & (Join-Path $bt.FullName "apksigner.bat") verify $built 2>$null
    $signed = ($LASTEXITCODE -eq 0)
    $ErrorActionPreference = $prevEap
    if (-not $signed) { throw "APK-ul nu este semnat corect." }
}

New-Item -ItemType Directory -Force (Join-Path $root "dist") | Out-Null
$apk = Join-Path $root "dist\BookDownloader-Android-$version.apk"
Copy-Item $built $apk -Force
$hash = (Get-FileHash $apk -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host "APK: $apk"
Write-Host "SHA-256: $hash"

# 2. commit + push
& $git add -A
& $git diff --cached --quiet
if ($LASTEXITCODE -ne 0) {
    & $git commit -m "Android $version" -m $Notes
    if ($LASTEXITCODE -ne 0) { throw "Commit-ul a eșuat." }
}
if (-not $NoPush) {
    & $git push
    if ($LASTEXITCODE -ne 0) { throw "Push-ul a eșuat." }
}

# 3. release-ul (aplicația verifică hash-ul din asset sau din linia SHA-256 de la final)
$body = "$Notes`n`nSHA-256: $hash"
$notesTmp = Join-Path $env:TEMP "bookdownloader-android-notes.md"
[IO.File]::WriteAllText($notesTmp, $body, (New-Object Text.UTF8Encoding $false))
& $gh release create $tag $apk --title "Book Downloader pentru Android $version" --notes-file $notesTmp --target main --latest=false
if ($LASTEXITCODE -ne 0) { throw "Crearea release-ului a eșuat." }
Remove-Item $notesTmp -ErrorAction SilentlyContinue
Write-Host "Publicat: $tag"
