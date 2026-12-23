#Requires -Version 7
# Checks files on VirusTotal and prints which antivirus engines report them.
#   $env:VT_API_KEY = "..."; .\tools\virustotal.ps1 Releases\Purgia-win-Setup.exe
# A file VirusTotal knows already is not uploaded again. One or two unknown engines are usually false alarms of an unsigned app,
# so it fails (exit code 1) only when Microsoft Defender reports a file or when at least -MaxDetections engines do.
# Uploaded files are shared with the antivirus companies - use it only for files that are public anyway.
param(
    [Parameter(Mandatory, Position = 0)][string[]]$Path,
    [int]$MaxDetections = 4,
    # the result as markdown is appended here (GitHub job summary)
    [string]$Summary,
    [string]$Api = "https://www.virustotal.com/api/v3",
    # the free key allows 4 requests a minute
    [int]$PauseSeconds = 16,
    [int]$TimeoutMinutes = 25
)
$ErrorActionPreference = "Stop"
if (-not $env:VT_API_KEY) { throw "Set `$env:VT_API_KEY (free at virustotal.com, your profile > API key)." }
$headers = @{ "x-apikey" = $env:VT_API_KEY; Accept = "application/json" }
$script:first = $true

function Invoke-Vt([string]$Url, [string]$Method = "Get", $Form) {
    for ($try = 1; ; $try++) {
        if (-not $script:first) { Start-Sleep -Seconds $PauseSeconds }
        $script:first = $false
        $request = @{ Uri = $Url; Method = $Method; Headers = $headers; TimeoutSec = 900 }
        if ($Form) { $request.Form = $Form }
        try { return Invoke-RestMethod @request }
        catch {
            $status = [int]($_.Exception.Response.StatusCode ?? 0)
            if ($status -eq 404) { return $null }
            if ($status -in 401, 403) { throw "VirusTotal refused the API key (HTTP $status)." }
            if ($try -ge 5) { throw }
            Write-Host "  HTTP $status, trying again..."
            Start-Sleep -Seconds ($PauseSeconds * $try)
        }
    }
}

$bad = $false
$rows = @()
foreach ($item in $Path | ForEach-Object { Get-Item $_ }) {
    $sha = (Get-FileHash $item.FullName -Algorithm SHA256).Hash.ToLower()
    Write-Host "$($item.Name)  $sha" -ForegroundColor Cyan
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)

    $report = Invoke-Vt "$Api/files/$sha"
    if (-not $report.data.attributes.last_analysis_date) {
        Write-Host "  uploading $([math]::Round($item.Length / 1MB)) MB..."
        $url = (Invoke-Vt "$Api/files/upload_url").data # needed above 32 MB, works for every size
        $id = (Invoke-Vt $url "Post" @{ file = $item }).data.id
        if (-not $id) { throw "VirusTotal did not accept $($item.Name)." }
        while ((Invoke-Vt "$Api/analyses/$id").data.attributes.status -ne "completed") {
            if ((Get-Date) -gt $deadline) { throw "The analysis of $($item.Name) did not finish in $TimeoutMinutes minutes." }
        }
        $report = Invoke-Vt "$Api/files/$sha"
    }

    $engines = @($report.data.attributes.last_analysis_results.PSObject.Properties | ForEach-Object { $_.Value })
    if ($engines.Count -eq 0) { throw "VirusTotal returned no results for $($item.Name)." }
    $hits = @($engines | Where-Object { $_.category -in "malicious", "suspicious" })
    $answered = @($engines | Where-Object { $_.category -in "malicious", "suspicious", "undetected", "harmless" }).Count
    $defender = @($hits | Where-Object { $_.engine_name -eq "Microsoft" }).Count -gt 0
    $failed = $defender -or $hits.Count -ge $MaxDetections
    if ($failed) { $bad = $true }

    Write-Host "  $($hits.Count) of $answered engines report it" -ForegroundColor $(if ($failed) { "Red" } elseif ($hits.Count) { "Yellow" } else { "Green" })
    foreach ($h in $hits) { Write-Host "    $($h.engine_name): $($h.result)" }
    $names = if ($hits.Count) { ($hits | ForEach-Object { "$($_.engine_name): ``$($_.result)``" }) -join "<br>" } else { "none" }
    $icon = if ($failed) { "❌" } elseif ($hits.Count) { "⚠️" } else { "✅" }
    $rows += "| $icon [$($item.Name)](https://www.virustotal.com/gui/file/$sha) | $($hits.Count) / $answered | $(if ($defender) { '**reported**' } else { 'clean' }) | $names |"
}

if ($Summary) {
    @("### VirusTotal", "", "| File | Detections | Microsoft Defender | Reported by |", "|---|---|---|---|") + $rows + "" | Add-Content $Summary -Encoding utf8
}
if ($bad) { Write-Host "Microsoft Defender or at least $MaxDetections engines report a file." -ForegroundColor Red; exit 1 }
