#Requires -Version 7
# Checks files on VirusTotal and prints which antivirus engines report them.
#   $env:VT_API_KEY = "..."; .\tools\virustotal.ps1 Releases\Purgia-win.msi
# A file VirusTotal knows already is not uploaded again. One or two unknown engines are usually false alarms of an unsigned app,
# so it fails (exit code 1) only when Microsoft Defender reports a file or when at least -MaxDetections engines do,
# or when a file could not be checked.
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

function Invoke-Vt([string]$Url) {
    for ($try = 1; ; $try++) {
        if (-not $script:first) { Start-Sleep -Seconds $PauseSeconds }
        $script:first = $false
        try { return Invoke-RestMethod $Url -Headers $headers -TimeoutSec 120 }
        catch {
            $status = [int]($_.Exception.Response.StatusCode ?? 0)
            if ($status -eq 404) { return $null }
            if ($status -in 401, 403) { throw "VirusTotal refused the API key (HTTP $status)." }
            if ($try -ge 5) { throw }
            Write-Host "  HTTP $status, trying again... $($_.ErrorDetails.Message)"
            Start-Sleep -Seconds ($PauseSeconds * $try)
        }
    }
}

# Returns the id of the analysis. curl, because VirusTotal answers HTTP 400 to the multipart form Invoke-RestMethod sends.
function Send-Vt([IO.FileInfo]$File) {
    $curl = (Get-Command curl -CommandType Application | Select-Object -First 1).Source
    for ($try = 1; $try -le 3; $try++) {
        $url = (Invoke-Vt "$Api/files/upload_url").data # needed above 32 MB; valid for one upload only, so every try gets a new one
        if (-not $url) { throw "VirusTotal gave no upload address." }
        # the key goes in through standard input, so it is not visible in the list of processes
        $answer = "header = `"x-apikey: $env:VT_API_KEY`"" |
            & $curl --silent --show-error --max-time 1200 --config - --form "file=@`"$($File.FullName.Replace('\', '/'))`"" --write-out "`n%{http_code}" $url
        $code = @($answer)[-1]
        $body = (@($answer) | Select-Object -SkipLast 1) -join "`n"
        if ($code -eq "200") { return ($body | ConvertFrom-Json).data.id }
        Write-Host "  upload refused (HTTP $code): $($body.Substring(0, [math]::Min(300, $body.Length)))"
        Start-Sleep -Seconds ($PauseSeconds * $try)
    }
    throw "VirusTotal did not accept $($File.Name)."
}

$bad = $false
$unchecked = @()
$rows = @()
foreach ($item in $Path | ForEach-Object { Get-Item $_ }) {
    try {
        $sha = (Get-FileHash $item.FullName -Algorithm SHA256).Hash.ToLower()
        Write-Host "$($item.Name)  $sha" -ForegroundColor Cyan
        $deadline = (Get-Date).AddMinutes($TimeoutMinutes)

        $report = Invoke-Vt "$Api/files/$sha"
        if (-not $report.data.attributes.last_analysis_date) {
            Write-Host "  uploading $([math]::Round($item.Length / 1MB)) MB..."
            $id = Send-Vt $item
            if (-not $id) { throw "VirusTotal accepted $($item.Name) but gave no analysis." }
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
    catch {
        # the other files are still checked and reported
        Write-Host "  not checked: $_" -ForegroundColor Red
        $unchecked += $item.Name
        $rows += "| ❔ $($item.Name) | not checked | | $("$_" -replace '\s+', ' ' -replace '\|', '/') |"
    }
}

if ($Summary) {
    @("### VirusTotal", "", "| File | Detections | Microsoft Defender | Reported by |", "|---|---|---|---|") + $rows + "" | Add-Content $Summary -Encoding utf8
}
if ($bad) { Write-Host "Microsoft Defender or at least $MaxDetections engines report a file." -ForegroundColor Red }
if ($unchecked) { Write-Host "Not checked: $($unchecked -join ', ')." -ForegroundColor Red }
if ($bad -or $unchecked) { exit 1 }
