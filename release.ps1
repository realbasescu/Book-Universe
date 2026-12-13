# Publică o versiune nouă pe GitHub Releases; aplicațiile instalate o găsesc și se actualizează singure.
#
# Pași:
#   1. schimbă versiunea în src\Program.cs (AssemblyVersion, de ex. 1.4.0.0 -> 1.5.0.0)
#   2. powershell -ExecutionPolicy Bypass -File release.ps1 -Notes "Ce s-a schimbat"
#
# Scriptul verifică build-ul local, face commit cu modificările, urcă codul și creează tag-ul vX.Y.Z (cu notele).
# Tag-ul pornește workflow-ul .github\workflows\release.yml, care construiește aplicația pe GitHub, o semnează prin
# SignPath (dacă e configurat; fiecare semnare se aprobă pe signpath.io) și publică release-ul cu installerul și hash-ul SHA-256.
#
#   -Local  vechiul flux: publică installerul construit pe acest calculator (nesemnat), fără GitHub Actions.
param(
    [Parameter(Mandatory = $true)][string]$Notes,
    [switch]$Local
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
Set-Location $root

$gh = (Get-Command gh -ErrorAction SilentlyContinue).Source
if (-not $gh) { $gh = "C:\Program Files\GitHub CLI\gh.exe" }
$git = (Get-Command git -ErrorAction SilentlyContinue).Source
if (-not $git) { $git = "C:\Program Files\Git\cmd\git.exe" }

# 1. build local (verifică că totul compilează; citește versiunea din src\Program.cs)
& (Join-Path $root "build.ps1")
$programCs = Get-Content (Join-Path $root "src\Program.cs") -Raw -Encoding UTF8
$null = $programCs -match 'AssemblyVersion\("(\d+)\.(\d+)\.(\d+)'
$version = "$($Matches[1]).$($Matches[2]).$($Matches[3])"
$tag = "v$version"
$installer = Join-Path $root "dist\BookDownloader-Setup-$version.exe"

$prevEap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
& $gh release view $tag *> $null
$exists = ($LASTEXITCODE -eq 0)
& $git rev-parse -q --verify "refs/tags/$tag" *> $null
$tagExists = ($LASTEXITCODE -eq 0)
$ErrorActionPreference = $prevEap
if ($exists -or $tagExists) { throw "Versiunea $tag există deja. Mărește versiunea în src\Program.cs." }

# 2. commit + push cu codul versiunii
& $git add -A
& $git diff --cached --quiet
if ($LASTEXITCODE -ne 0) {
    & $git commit -m "Versiunea $version" -m $Notes
    if ($LASTEXITCODE -ne 0) { throw "Commit-ul a eșuat." }
}
& $git push
if ($LASTEXITCODE -ne 0) { throw "Push-ul a eșuat." }

if ($Local) {
    # 3a. vechiul flux: release-ul cu installerul construit aici
    if (-not (Test-Path $installer)) { throw "Lipsește installerul $installer (e instalat Inno Setup?)." }
    $hash = (Get-FileHash $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    $notesFile = Join-Path $env:TEMP "bookdownloader-release-notes.md"
    [IO.File]::WriteAllText($notesFile, "$Notes`n`nSHA-256: $hash", (New-Object Text.UTF8Encoding $false))
    & $gh release create $tag $installer --title "Book Downloader $version" --notes-file $notesFile --target main
    if ($LASTEXITCODE -ne 0) { throw "Crearea release-ului a eșuat." }
    Remove-Item $notesFile -ErrorAction SilentlyContinue
    Write-Host "Publicat: $tag"
    return
}

# 3b. tag-ul adnotat (mesajul lui devine notele release-ului) pornește workflow-ul de pe GitHub
& $git tag -a $tag -m $Notes
if ($LASTEXITCODE -ne 0) { throw "Crearea tag-ului a eșuat." }
& $git push origin $tag
if ($LASTEXITCODE -ne 0) { throw "Push-ul tag-ului a eșuat." }
$repo = (& $gh repo view --json nameWithOwner -q .nameWithOwner)
Write-Host "Tag-ul $tag a fost urcat. Build-ul și publicarea rulează pe GitHub: https://github.com/$repo/actions"
Write-Host "Dacă semnarea SignPath e configurată, aprobă cererile de semnare pe https://app.signpath.io (două: exe-ul și installerul)."
