# Starts Purgia as a new user sees it: default settings, first start, the tour. Your own settings and logs are not touched.
# Cleaning and the other tools work for real - only Purgia's own data are separate.
#   .\tools\run-clean.ps1          new user every time
#   .\tools\run-clean.ps1 -Keep    continue with the data of the last -Keep run (second start, learning...)
param([switch]$Keep)
$ErrorActionPreference = "Stop"
Set-Location (Split-Path -Parent $PSScriptRoot)

$data = Join-Path ([IO.Path]::GetTempPath()) "purgia-clean-user"
if (-not $Keep -and (Test-Path $data)) { Remove-Item $data -Recurse -Force }
$before = $env:PURGIA_DATA
try {
    $env:PURGIA_DATA = $data
    Write-Host "Data folder: $data" -ForegroundColor Cyan
    dotnet run --project src\Purgia.Wpf
}
finally { $env:PURGIA_DATA = $before }
