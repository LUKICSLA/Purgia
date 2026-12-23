# Everything worth checking before a push, the same as CI: build, core smoke tests, self-test of the app.
#   .\tools\check.ps1            all
#   .\tools\check.ps1 -Core      only the core tests (fast)
param([switch]$Core)
$ErrorActionPreference = "Stop"
Set-Location (Split-Path -Parent $PSScriptRoot)
$watch = [Diagnostics.Stopwatch]::StartNew()

if (-not $Core) {
    Write-Host "Build" -ForegroundColor Cyan
    dotnet build Purgia.sln -c Release --nologo -v quiet
    if ($LASTEXITCODE) { throw "The build failed." }
}

Write-Host "`nCore smoke tests" -ForegroundColor Cyan
$out = dotnet run --project tests\Purgia.Core.SmokeTests -c Release
$failed = $LASTEXITCODE
if ($failed) { $out | Where-Object { $_ -match 'FAIL|EXCEPTION|error' } | Write-Host -ForegroundColor Red; throw "Core smoke tests failed." }
$out | Select-Object -Last 1 | Write-Host

if (-not $Core) {
    Write-Host "`nSelf-test of the app" -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot "self-test.ps1")
}
Write-Host ("`nAll good ({0:N0} s)." -f $watch.Elapsed.TotalSeconds) -ForegroundColor Green
