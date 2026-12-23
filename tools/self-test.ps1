# Runs the self-test of a built Purgia.exe: opens the real window off-screen and walks through every page, the tour, the user guide and Settings.
# Uses a temporary data folder - your settings are not touched. Fails (throws) when anything in Purgia fails.
param(
    # default: the Release build of this repository
    [string]$Exe
)
$ErrorActionPreference = "Stop"
if (-not $Exe) { $Exe = Join-Path $PSScriptRoot "..\src\Purgia.Wpf\bin\Release\net10.0-windows\Purgia.exe" }
if (-not (Test-Path $Exe)) { throw "$Exe not found - build it first (tools\check.ps1 does everything)." }
$Exe = (Resolve-Path $Exe).Path

$report = Join-Path ([IO.Path]::GetTempPath()) "purgia-self-test-$PID.txt"
if (Test-Path $report) { Remove-Item $report }
# a window app returns to the console at once - wait for it; the app itself gives up after 4 minutes
$p = Start-Process $Exe -ArgumentList "--self-test", "`"$report`"" -PassThru
$null = $p.Handle # keeps the exit code readable after the process ends
if (-not $p.WaitForExit(300000)) { $p.Kill(); throw "The self-test did not end." }

if (Test-Path $report) {
    foreach ($line in Get-Content $report -Encoding utf8) {
        $color = if ($line -match '^\s+FAIL') { "Red" } elseif ($line -match '^\s+WARN') { "Yellow" } else { "Gray" }
        Write-Host $line -ForegroundColor $color
    }
    Remove-Item $report
}
else { throw "Purgia ended without a report (exit code $($p.ExitCode)) - it did not even start." }
if ($p.ExitCode -ne 0) { throw "Self-test failed (exit code $($p.ExitCode))." }
