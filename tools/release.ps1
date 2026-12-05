param(
    [switch]$Upload,
    [switch]$SkipTests,
    [string]$RepoUrl = "https://github.com/LUKICSLA/Purgia"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$csproj = "src\Purgia.Wpf\Purgia.Wpf.csproj"
[xml]$proj = Get-Content $csproj
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw "Version not found in $csproj" }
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
dotnet publish $csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:DebugType=none -p:DebugSymbols=false -o $publishDir
if ($LASTEXITCODE) { throw "dotnet publish failed" }

# previous release -> delta package (no release yet / offline is fine: only a full package is made)
$ErrorActionPreference = "Continue" # vpk logs to stderr; Windows PowerShell would treat that as fatal
$tokenArgs = if ($env:GITHUB_TOKEN) { @("--token", $env:GITHUB_TOKEN) } else { @() } # avoids API rate limits in CI
dotnet vpk download github --repoUrl $RepoUrl -o $releasesDir @tokenArgs
$downloadFailed = $LASTEXITCODE
$ErrorActionPreference = "Stop"
if ($downloadFailed) { Write-Warning "Previous release not downloaded - building a full package only." }

dotnet vpk pack --packId Purgia --packVersion $version --packDir $publishDir --mainExe Purgia.exe `
    --packTitle Purgia --packAuthors "Lukas Maar" --icon "src\Purgia.Wpf\Assets\purgia.ico" -o $releasesDir
if ($LASTEXITCODE) { throw "vpk pack failed" }

Write-Host "`nSHA-256:" -ForegroundColor Cyan
Get-ChildItem $releasesDir -File | Where-Object { $_.Name -match "Setup\.exe$|Portable\.zip$" } |
    ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }

if ($Upload) {
    dotnet vpk upload github --repoUrl $RepoUrl --token $env:GITHUB_TOKEN -o $releasesDir `
        --tag "v$version" --releaseName "Purgia $version"
    if ($LASTEXITCODE) { throw "vpk upload failed" }
    Write-Host "Draft release v$version created - add notes and the SHA-256 checksums, then publish it." -ForegroundColor Green
}
elseif (-not $env:CI) {
    $setup = Get-ChildItem $releasesDir -Filter "*Setup.exe" | Select-Object -First 1
    if ($setup) {
        Write-Host ("`nDone: {0} ({1:N1} MB)" -f $setup.FullName, ($setup.Length / 1MB)) -ForegroundColor Green
        Start-Process explorer.exe "/select,`"$($setup.FullName)`""
    }
}
