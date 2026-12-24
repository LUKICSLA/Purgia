# Installation test: the released version (Setup.exe) -> update to this one -> move to Program Files -> weekly task as SYSTEM -> update in Program Files -> newer .msi -> uninstall -> Setup.exe twice
#   Installs and uninstalls Purgia for real, so it runs only in Windows Sandbox or in GitHub Actions, never on somebody's PC
#   -Old   Setup.exe of the released version
#   -New   vpk output of the tested version (Purgia-win.msi, full nupkg, releases.win.json)
#   -Next  vpk output of a higher version
#   -Task  weekly task from: dotnet run --project tests\Purgia.Core.SmokeTests -- --defrag-task "C:\Program Files\Purgia\current\Purgia.exe" task.xml
param(
    [Parameter(Mandatory)][string]$Old,
    [Parameter(Mandatory)][string]$New,
    [Parameter(Mandatory)][string]$Next,
    [Parameter(Mandatory)][string]$Task,
    [string]$Log = "test-install.txt"
)
$ErrorActionPreference = "Stop"
if (-not $env:GITHUB_ACTIONS -and $env:USERNAME -ne "WDAGUtilityAccount") { throw "Only for Windows Sandbox and GitHub Actions: it installs and removes Purgia on this PC." }

$script:failed = 0
function Say([string]$Text) { $Text | Write-Host; Add-Content -LiteralPath $Log -Value $Text -Encoding utf8 }
function Check([bool]$Ok, [string]$Name) { if ($Ok) { Say "  OK   $Name" } else { $script:failed++; Say "  FAIL $Name" } }
function Wait-Until([scriptblock]$Condition, [int]$Seconds = 60) {
    $end = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $end) { if (& $Condition) { return $true }; Start-Sleep -Milliseconds 500 }
    return [bool](& $Condition)
}
function Invoke-Wait([string]$File, [string[]]$Arguments, [int]$Seconds = 240) {
    $p = Start-Process -FilePath $File -ArgumentList $Arguments -PassThru
    $null = $p.Handle # keeps the exit code
    if (-not $p.WaitForExit($Seconds * 1000)) { Stop-Process -Id $p.Id -Force; return -1 }
    return $p.ExitCode
}
function Get-Version([string]$Root) { try { ([xml](Get-Content "$Root\current\sq.version" -Raw)).package.metadata.version } catch { "" } }
function Stop-Purgia { Get-Process Purgia -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 1 }
function Get-Tool([string]$Command) { cmd /c "$Command 2>&1" | Out-String }

$user = "$env:LOCALAPPDATA\Purgia"
$data = "$env:LOCALAPPDATA\PurgiaData"
$all = "$env:ProgramFiles\Purgia"
$exe = "$all\current\Purgia.exe"
$weekly = "Purgia\Scheduled defragmentation"
$cleanup = "Purgia\Automatic cleanup ($([Security.Principal.WindowsIdentity]::GetCurrent().User.Value))"
$newVersion = ((Get-ChildItem $New -Filter "*-full.nupkg" | Select-Object -First 1).Name -replace '^Purgia-|-full\.nupkg$', '')
$nextVersion = ((Get-ChildItem $Next -Filter "*-full.nupkg" | Select-Object -First 1).Name -replace '^Purgia-|-full\.nupkg$', '')

try {
    Say "== released version"
    Check ((Invoke-Wait $Old @("--silent")) -eq 0) "Setup.exe of the released version"
    $oldVersion = Get-Version $user
    Check ($oldVersion -ne "") "installed in the user's folder: $oldVersion"
    New-Item -ItemType Directory -Force "$user\logs", "$user\registry-backups", "$env:APPDATA\Purgia" | Out-Null
    "my log" | Set-Content "$user\logs\mine.log"; "my backup" | Set-Content "$user\registry-backups\mine.reg"
    '{ "AutoCleanSchedule": "Daily", "AutoCleanTime": "23:45", "CheckForAppUpdates": false, "MenuFavorites": [ "test" ] }' | Set-Content "$env:APPDATA\Purgia\settings.json" -Encoding ascii
    Get-Tool "schtasks /Create /F /SC DAILY /ST 23:45 /TN `"Purgia\Automatic cleanup`" /TR `"\`"$user\current\Purgia.exe\`" --auto-clean`"" | Out-Null

    Say "== update by the updater of the released version"
    $package = (Get-ChildItem $New -Filter "*-full.nupkg" | Select-Object -First 1).FullName
    Check ((Invoke-Wait "$user\Update.exe" @("--silent", "apply", "--norestart", "--package", "`"$package`"")) -eq 0) "Update.exe applied the new package"
    Check ((Get-Version $user) -eq $newVersion) "updated in place: $(Get-Version $user)"
    explorer.exe "$user\current\Purgia.exe"
    Check (Wait-Until { (Get-Process Purgia -ErrorAction SilentlyContinue).MainWindowHandle -ne 0 }) "the new version opens from the user's folder"

    Say "== move to Program Files"
    [Environment]::SetEnvironmentVariable("PURGIA_TEST_FEED", $New, "Machine")
    $code = Invoke-Wait "$user\current\Purgia.exe" @("--install-all-users")
    Check ($code -eq 0) "installed for all users ($code)"
    Check ((Test-Path $exe) -and (Get-Version $all) -eq $newVersion) "Purgia $(Get-Version $all) is in Program Files"
    Check (-not (Get-ChildItem "$env:windir\Temp" -Filter "purgia_*" -Directory)) "no installer left behind"
    Stop-Purgia
    explorer.exe $exe
    Check (Wait-Until { -not (Test-Path "$user\current") }) "the first start removed the program in the user's folder"
    Start-Sleep 3
    Check ((Test-Path "$data\logs\mine.log") -and (Test-Path "$data\registry-backups\mine.reg")) "logs and backups are out of the program folder"
    Check ((Get-Content "$env:APPDATA\Purgia\settings.json" -Raw) -match '"Daily"') "settings stayed"
    Check (-not (Test-Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Purgia")) "only one entry in installed apps"
    Check (Test-Path "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MSI:Purgia") "the entry of the new installation"
    Check ((Get-Tool "schtasks /Query /XML /TN `"$cleanup`"") -match [regex]::Escape($exe)) "the daily cleanup starts Purgia in Program Files"
    $links = @(Get-ChildItem ([Environment]::GetFolderPath("Desktop")), ([Environment]::GetFolderPath("Programs")), ([Environment]::GetFolderPath("CommonDesktopDirectory")), ([Environment]::GetFolderPath("CommonPrograms")) -Filter "Purgia*.lnk")
    $targets = @($links | ForEach-Object { (New-Object -ComObject WScript.Shell).CreateShortcut($_.FullName).TargetPath })
    Check ($targets.Count -ge 1 -and -not ($targets | Where-Object { -not $_.StartsWith($all) })) "shortcuts: $($targets -join ', ')"
    Check ($null -ne (Get-Process Purgia -ErrorAction SilentlyContinue)) "Purgia runs from Program Files"

    Say "== weekly defragmentation"
    # the same task, only without waiting until nobody uses the PC or for the charger
    $now = "$env:PUBLIC\task-now.xml"
    (Get-Content $Task -Raw) -replace '<RunOnlyIfIdle>true', '<RunOnlyIfIdle>false' -replace '<(DisallowStartIfOnBatteries|StopIfGoingOnBatteries|StopOnIdleEnd|RestartOnIdle)>true', '<$1>false' | Set-Content $now -Encoding Unicode
    $out = Get-Tool "schtasks /Create /F /TN `"$weekly`" /XML `"$now`""
    Check ($LASTEXITCODE -eq 0) "the task was created: $($out.Trim())"
    $seen = "$env:PUBLIC\seen.txt"
    cmd /c "runas /trustlevel:0x20000 `"cmd /c schtasks /Query /XML /TN \`"$weekly\`" > $seen 2>&1`"" | Out-Null
    Check ((Wait-Until { (Test-Path $seen) -and (Get-Content $seen -Raw) } 15) -and (Get-Content $seen -Raw) -match "S-1-5-18") "a process with normal rights sees the task"
    cmd /c "runas /trustlevel:0x20000 `"schtasks /Delete /F /TN \`"$weekly\`"`"" | Out-Null
    Start-Sleep 2
    Get-Tool "schtasks /Query /TN `"$weekly`"" | Out-Null
    Check ($LASTEXITCODE -eq 0) "but cannot delete it"
    Get-Tool "schtasks /Run /TN `"$weekly`"" | Out-Null
    Check (Wait-Until { Test-Path "$all\last-defrag.txt" } 90) "Purgia ran as SYSTEM: $(Get-Content "$all\last-defrag.txt" -ErrorAction SilentlyContinue)"

    if (-not (Test-Path "$all\last-defrag.txt")) { Say (Get-Tool "schtasks /Query /V /FO LIST /TN `"$weekly`"") }

    Say "== update in Program Files"
    [Environment]::SetEnvironmentVariable("PURGIA_TEST_FEED", $Next, "Machine")
    Check ((Invoke-Wait $exe @("--update-all-users", "stable")) -eq 0) "downloaded as administrator"
    Check (Wait-Until { (Get-Version $all) -eq $nextVersion } 120) "updated: $(Get-Version $all)"
    Check (Wait-Until { Get-Process Purgia -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } }) "Purgia started again"
    Check (-not (Test-Path "$user\packages\*.nupkg")) "nothing was unpacked from the user's folder"
    Remove-Item "$all\last-defrag.txt" -ErrorAction SilentlyContinue
    Get-Tool "schtasks /Run /TN `"$weekly`"" | Out-Null
    Check (Wait-Until { Test-Path "$all\last-defrag.txt" } 90) "the weekly task still works, the updated files are protected"

    Say "== a newer .msi over the installed one"
    Stop-Purgia
    $msi = (Get-ChildItem $Next -Filter "*.msi" | Select-Object -First 1).FullName
    Check ((Invoke-Wait "msiexec.exe" @("/i", "`"$msi`"", "/qn", "/norestart")) -in 0, 3010) "installed over the old one"
    Check ((Get-Version $all) -eq $nextVersion) "Program Files has $(Get-Version $all)"
    $note = "$env:APPDATA\Purgia\removed-tasks.txt"
    Check ((Test-Path $note) -and (Get-Content $note -Raw) -match "cleanup" -and (Get-Content $note -Raw) -match "defragmentation") "the removed tasks are noted"
    explorer.exe $exe
    Check (Wait-Until { (Get-Tool "schtasks /Query /XML /TN `"$cleanup`"") -match [regex]::Escape($exe) }) "the first start created the automatic cleanup again"
    Check (Test-Path "$data\registry-backups\mine.reg") "backups stayed"
    Stop-Purgia
    Get-Tool "schtasks /Create /F /TN `"$weekly`" /XML `"$now`"" | Out-Null # Purgia asks first, here nobody answers

    Say "== somebody opens the program to all users"
    Stop-Purgia
    icacls "$all\current\Purgia.dll" /grant "*S-1-5-32-545:(M)" | Out-Null
    Remove-Item "$all\last-defrag.txt" -ErrorAction SilentlyContinue
    Get-Tool "schtasks /Run /TN `"$weekly`"" | Out-Null
    Check (Wait-Until { Get-Tool "schtasks /Query /TN `"$weekly`"" | Out-Null; $LASTEXITCODE -ne 0 } 60) "the weekly task removed itself"
    Check (-not (Test-Path "$all\last-defrag.txt")) "and did not defragment"

    Say "== uninstall"
    $entry = Get-ItemProperty "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MSI:Purgia"
    $code = $entry.UninstallString -replace '^.*(\{[^}]+\}).*$', '$1'
    Check ((Invoke-Wait "msiexec.exe" @("/x", $code, "/qn")) -eq 0) "uninstalled"
    Check (-not (Test-Path $exe)) "Program Files is clean"
    Check (Test-Path "$env:APPDATA\Purgia\settings.json") "settings stay"
    Check (Test-Path "$data\registry-backups\mine.reg") "backups stay"

    Say "== Setup.exe twice, then uninstall"
    $setup = (Get-ChildItem $New -Filter "*Setup.exe" | Select-Object -First 1).FullName
    Check ((Invoke-Wait $setup @("--silent")) -eq 0) "Setup.exe"
    Check ((Invoke-Wait $setup @("--silent")) -eq 0) "Setup.exe over the installed copy"
    Check (Test-Path "$data\registry-backups\mine.reg") "backups stay"
    Check ((Invoke-Wait "$user\Update.exe" @("--silent", "uninstall")) -eq 0) "uninstalled"
    Check (Test-Path "$data\registry-backups\mine.reg") "backups stay after the uninstall"
}
catch { $script:failed++; Say "  FAIL $($_.Exception.Message) $($_.ScriptStackTrace)" }
finally { [Environment]::SetEnvironmentVariable("PURGIA_TEST_FEED", $null, "Machine") }
Say "$(if ($script:failed) { "$script:failed FAILED" } else { 'ALL OK' })"
exit [Math]::Min(1, $script:failed)
