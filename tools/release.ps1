param(
    [switch]$Upload,
    [switch]$SkipTests,
    [string]$RepoUrl = "https://github.com/LUKICSLA/Purgia",
    # markdown file shown as the release notes and in the app's "What's new" window (default: generated from the commits since the previous stable tag)
    [string]$ReleaseNotes,
    # build this version instead of <Version> in the project (promote.yml)
    [string]$Version,
    # commit the release tag is created on; default: the tag exists already, or the newest commit of main
    [string]$Commit
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

# Changelog for the update package when no -ReleaseNotes file is given: commit subjects since the previous stable tag vX.Y.Z.
# Velopack packs it into the update; the app shows it in the "What's new" window after updating.
function New-ReleaseNotes([string]$AppName, [string]$Version, [string]$Path) {
    $prev = git tag --list "v*" --sort=-v:refname |
        Where-Object { $_ -match '^v\d+\.\d+\.\d+$' -and $_ -ne "v$Version" } | Select-Object -First 1
    $range = if ($prev) { "$prev..HEAD" } else { "HEAD" }
    $log = @(git log $range --no-merges --pretty="format:- %s (%h)" |
        Where-Object { $_ -and $_ -notmatch '^- (bump|set|update) version\b' })
    if (-not $prev) { $log = @($log | Select-Object -First 30) }
    if ($log.Count -eq 0) { $log = @("- Maintenance release") }
    $intro = if ($prev) { "Changes since $prev`:" } else { "Latest changes:" }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    @("## $AppName $Version", "", $intro, "", ($log -join "`n")) | Set-Content $Path -Encoding utf8
    Write-Host "Release notes ($Path):" -ForegroundColor Cyan
    Get-Content $Path | Write-Host
}
Set-Location $root

$csproj = "src\Purgia.Wpf\Purgia.Wpf.csproj"
[xml]$proj = Get-Content $csproj
if (-not $Version) { $Version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version }
if (-not $Version) { throw "Version not found in $csproj" }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "$Version is not a stable version number (X.Y.Z)" }
Write-Host "Purgia $version" -ForegroundColor Cyan

$sdks = (dotnet --list-sdks 2>$null) -join "`n"
if ($sdks -notmatch '(?m)^10\.') { throw ".NET 10 SDK is missing. Install it: winget install Microsoft.DotNet.SDK.10" }

if ($Upload) {
    # fail before building: vpk cannot upload into an existing release
    if (-not $env:GITHUB_TOKEN) { throw "Set `$env:GITHUB_TOKEN to upload." }
    $api = $RepoUrl -replace "^https://github\.com/", "https://api.github.com/repos/"
    $headers = @{ Authorization = "Bearer $env:GITHUB_TOKEN"; Accept = "application/vnd.github+json"; "User-Agent" = "purgia-release" }
    $exists = $true
    try { Invoke-RestMethod "$api/releases/tags/v$version" -Headers $headers | Out-Null }
    catch {
        if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { $exists = $false } else { throw }
    }
    if ($exists) {
        throw "Release v$version already exists on GitHub. Increase <Version> in $csproj (and the tag) and try again."
    }
}

$publishDir = Join-Path $root "artifacts\velopack-publish"
$releasesDir = Join-Path $root "Releases"

dotnet tool restore
if ($LASTEXITCODE) { throw "dotnet tool restore failed" }

if (-not $SkipTests) {
    Write-Host "`nCore smoke tests" -ForegroundColor Cyan
    dotnet run --project tests\Purgia.Core.SmokeTests -c Release
    if ($LASTEXITCODE) { throw "Smoke tests failed (run with -SkipTests to build anyway)" }
}

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
# start clean: leftovers of this or a higher version would make vpk refuse to pack; the previous release is re-downloaded below
if (Test-Path $releasesDir) { Remove-Item $releasesDir -Recurse -Force }
dotnet publish $csproj -c Release -r win-x64 --self-contained true "-p:Version=$Version" `
    -p:PublishSingleFile=false -p:DebugType=none -p:DebugSymbols=false -o $publishDir
if ($LASTEXITCODE) { throw "dotnet publish failed" }

# the app that will be packed, not just its code (commits older than the self-test do not have the script)
if (-not $SkipTests -and (Test-Path "tools\self-test.ps1")) {
    Write-Host "`nSelf-test of the published app" -ForegroundColor Cyan
    & "tools\self-test.ps1" -Exe (Join-Path $publishDir "Purgia.exe")
}

# previous release -> delta package (no release yet / offline is fine: only a full package is made)
$ErrorActionPreference = "Continue" # vpk logs to stderr; Windows PowerShell would treat that as fatal
$tokenArgs = if ($env:GITHUB_TOKEN) { @("--token", $env:GITHUB_TOKEN) } else { @() } # avoids API rate limits in CI
dotnet vpk download github --repoUrl $RepoUrl -o $releasesDir @tokenArgs
$downloadFailed = $LASTEXITCODE
$ErrorActionPreference = "Stop"
if ($downloadFailed) { Write-Warning "Previous release not downloaded - building a full package only." }

if (-not $ReleaseNotes) {
    $ReleaseNotes = Join-Path $root "artifacts\release-notes.md"
    New-ReleaseNotes -AppName "Purgia" -Version $version -Path $ReleaseNotes
}
# Purgia-win.msi installs into Program Files. Setup.exe and the packages keep their names and contents: installed copies update from them
dotnet vpk pack --packId Purgia --packVersion $version --packDir $publishDir --mainExe Purgia.exe `
    --packTitle Purgia --packAuthors "Lukas Maar" --icon "src\Purgia.Wpf\Assets\purgia.ico" -o $releasesDir `
    --releaseNotes (Resolve-Path $ReleaseNotes).Path --msi --instLocation PerMachine `
    --msiDialogBackground installer\dialog.bmp --msiTopBanner installer\banner.bmp `
    --instWelcome installer\welcome.txt --instConclusion installer\finish.txt
if ($LASTEXITCODE) { throw "vpk pack failed" }

Write-Host "`nSHA-256:" -ForegroundColor Cyan
$checksums = @(Get-ChildItem $releasesDir -File | Where-Object { $_.Name -match "\.msi$|Setup\.exe$|Portable\.zip$" } |
    ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name })
$checksums | Write-Host

if ($Upload) {
    # published at once (no draft): installed stable copies are offered it right away
    $commitArgs = if ($Commit) { @("--targetCommitish", $Commit) } else { @() }
    dotnet vpk upload github --repoUrl $RepoUrl --token $env:GITHUB_TOKEN -o $releasesDir `
        --tag "v$version" --releaseName "Purgia $version" --publish @commitArgs
    if ($LASTEXITCODE) { throw "vpk upload failed" }
    # release page text: the generated notes (the same ones the app shows as "What's new") + SHA-256 checksums
    try {
        $body = (Get-Content $ReleaseNotes -Raw).Trim() + "`n`n### SHA-256`n`n" + '```text' + "`n" + ($checksums -join "`n") + "`n" + '```'
        $release = Invoke-RestMethod "$api/releases/tags/v$version" -Headers $headers
        $json = @{ body = $body } | ConvertTo-Json
        Invoke-RestMethod "$api/releases/$($release.id)" -Method Patch -Headers $headers `
            -ContentType "application/json; charset=utf-8" -Body ([System.Text.Encoding]::UTF8.GetBytes($json)) | Out-Null
    }
    catch { Write-Warning "Release published, but its text was not updated: $($_.Exception.Message)" }
    Write-Host "Release v$version published." -ForegroundColor Green
}
elseif (-not $env:CI) {
    $setup = Get-ChildItem $releasesDir -Filter "*.msi" | Select-Object -First 1
    if ($setup) {
        Write-Host ("`nDone: {0} ({1:N1} MB)" -f $setup.FullName, ($setup.Length / 1MB)) -ForegroundColor Green
        Start-Process explorer.exe "/select,`"$($setup.FullName)`""
    }
}
