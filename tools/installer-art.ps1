# Draws the pictures of the .msi installer (installer\dialog.bmp, banner.bmp) from installer\art.html with Microsoft Edge.
# Run it after a change of art.html or of the logo, the pictures are part of the repository.
param([int]$Scale = 2) # twice the size Windows Installer asks for, so that they stay sharp on displays with scaling

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing
$dir = Join-Path (Split-Path $PSScriptRoot) "installer"
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
$temp = Join-Path $env:TEMP "purgia-art-$PID"
New-Item -ItemType Directory $temp | Out-Null
try {
    foreach ($picture in @{ Name = "dialog"; Hash = "a"; Width = 493; Height = 312 }, @{ Name = "banner"; Hash = "b"; Width = 493; Height = 58 }) {
        $png = Join-Path $temp "$($picture.Name).png"
        $url = ([Uri](Join-Path $dir "art.html")).AbsoluteUri + "#" + $picture.Hash
        # the window is taller than the picture, Edge has a minimum height
        $edgeArgs = "--headless=new --disable-gpu --no-first-run --hide-scrollbars --allow-file-access-from-files `"--user-data-dir=$temp\edge`" --force-device-scale-factor=$Scale --window-size=600,600 `"--screenshot=$png`" `"$url`""
        Start-Process $edge $edgeArgs -Wait
        $shot = [System.Drawing.Image]::FromFile($png)
        $bmp = New-Object System.Drawing.Bitmap ($picture.Width * $Scale), ($picture.Height * $Scale), ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.DrawImage($shot, 0, 0, $shot.Width, $shot.Height)
        $bmp.Save((Join-Path $dir "$($picture.Name).bmp"), [System.Drawing.Imaging.ImageFormat]::Bmp)
        $g.Dispose(); $bmp.Dispose(); $shot.Dispose()
    }
}
finally { Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue }
Get-ChildItem $dir -Filter *.bmp | ForEach-Object { "$($_.Name)  $([math]::Round($_.Length / 1KB)) KB" }
