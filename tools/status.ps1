# What is where: the newest stable version, the newest nightly, and the commits that wait for each of them.
# Reads only git (fetches the tags first), so no GitHub token is needed.
$ErrorActionPreference = "Stop"
Set-Location (Split-Path -Parent $PSScriptRoot)
git fetch --quiet --tags --prune origin
if ($LASTEXITCODE) { Write-Warning "GitHub was not reached - showing the state of the last fetch." }

function Get-Commits([string]$Range) { @(git log $Range --no-merges --pretty="format:  %h %s" | Where-Object { $_ }) }
function Show([string]$Title, $Commits, [string]$None) {
    Write-Host "`n$Title" -ForegroundColor Cyan
    if ($Commits.Count -eq 0) { Write-Host "  $None" -ForegroundColor DarkGray; return }
    $Commits | Select-Object -First 30 | Write-Host
    if ($Commits.Count -gt 30) { Write-Host "  ... and $($Commits.Count - 30) more" }
}

$tags = @(git tag --list "v*")
$stable = $tags | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' } | Sort-Object { [version]$_.Substring(1) } -Descending | Select-Object -First 1
# 1.0.11-nightly.20261224.15: the version first, then the number of the build
$nightly = $tags | Where-Object { $_ -match '^v\d+\.\d+\.\d+-nightly\.\d+\.\d+$' } |
    Sort-Object { [version]($_.Substring(1) -replace '-.*') }, { [int]($_ -split '\.')[-1] } -Descending | Select-Object -First 1

Write-Host "Stable:  $(if ($stable) { $stable } else { 'none' })"
Write-Host "Nightly: $(if ($nightly) { $nightly } else { 'none' })"

if ($nightly) {
    $since = if ($stable) { "$stable..$nightly" } else { $nightly }
    Show "In nightly, not in stable - 'Promote nightly to stable' would release:" (Get-Commits $since) "nothing, stable has it all"
}
$from = if ($nightly) { "$nightly..origin/main" } elseif ($stable) { "$stable..origin/main" } else { "origin/main" }
Show "On main, waiting for the next nightly:" (Get-Commits $from) "nothing"
Show "Only on this PC, not pushed:" (Get-Commits "origin/main..HEAD") "nothing"

$changed = @(git status --short)
if ($changed.Count) { Write-Host "`n$($changed.Count) changed files are not committed." -ForegroundColor Yellow }
