@echo off
rem Purgia - builds the Velopack installer, portable zip and update packages into Releases\. Double-click to run.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\release.ps1" %*
echo.
pause
