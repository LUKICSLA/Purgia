# Tries MBR rescue on real Windows: makes two small virtual disks (MBR and GPT) in Temp, breaks their first sector,
# repairs it with the code of Purgia and checks that the files are still there. No other disk is written to.
# Usage: run as administrator: powershell -ExecutionPolicy Bypass -File tools\test-mbr.ps1
$ErrorActionPreference = 'Stop'
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this script as administrator.' }

$project = Join-Path $PSScriptRoot '..\tests\Purgia.Core.SmokeTests'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('purgia-mbr-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $temp | Out-Null
$env:PURGIA_DATA = Join-Path $temp 'purgia'
$failed = 0

function Invoke-DiskPart([string[]]$lines) {
    $script = Join-Path $temp 'diskpart.txt'
    $lines | Set-Content $script -Encoding ASCII
    $output = diskpart /s $script
    if ($LASTEXITCODE) { throw ($output -join "`n") }
}

try {
    dotnet build $project -c Release -v q
    if ($LASTEXITCODE) { throw 'The build failed.' }
    foreach ($style in 'MBR', 'GPT') {
        $file = Join-Path $temp "$style.vhd"
        try {
            Invoke-DiskPart "create vdisk file=""$file"" maximum=300 type=fixed", "select vdisk file=""$file""", 'attach vdisk'
            $number = (Get-DiskImage -ImagePath $file).Number
            $disk = Get-Disk -Number $number
            if ($disk.Size -gt 1GB -or $disk.FriendlyName -notlike '*Virtual Disk*') { throw "Disk $number is not the virtual disk." }
            Initialize-Disk -Number $number -PartitionStyle $style
            foreach ($fs in 'NTFS', 'exFAT') {
                $volume = New-Partition -DiskNumber $number -Size 100MB -AssignDriveLetter | Format-Volume -FileSystem $fs -Confirm:$false
                Set-Content -Path "$($volume.DriveLetter):\purgia-test.txt" -Value "$style $fs" -Encoding ASCII
                Write-VolumeCache -DriveLetter $volume.DriveLetter
            }
            dotnet run --project $project -c Release --no-build -- --mbr-disk $number
            if ($LASTEXITCODE) { $failed++ }
        }
        finally {
            if (Test-Path $file) { Dismount-DiskImage -ImagePath $file -ErrorAction SilentlyContinue | Out-Null }
        }
    }
}
finally {
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:PURGIA_DATA
}
if ($failed) { Write-Host "MBR rescue: $failed of 2 disks FAILED" -ForegroundColor Red; exit 1 }
Write-Host 'MBR rescue works on both virtual disks.' -ForegroundColor Green
