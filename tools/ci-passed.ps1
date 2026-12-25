# Stops a stable release whose commit has not passed "Build & test" (used by .github/workflows/promote.yml and release.yml).
# Needs the whole history (fetch-depth: 0) and a token in $env:GH_TOKEN.
param(
    [Parameter(Mandatory)][string]$Commit,
    # owner/name; in a workflow the repository it runs in
    [string]$Repo = $env:GITHUB_REPOSITORY
)
$ErrorActionPreference = "Stop"
if (-not $Repo) { throw "Which repository? Add -Repo owner/name." }

# "Build & test" does not run for a push that changes only these files (the same list as paths-ignore in ci.yml)
$untested = ":(exclude,glob)**/*.md", ":(exclude)LICENSE", ":(exclude)web", ":(exclude).github/workflows/pages.yml"

$cancelled = $null
$history = @(git rev-list --first-parent -n 100 $Commit)
if ($LASTEXITCODE -or -not $history) { throw "Commit $Commit was not found." }
foreach ($c in $history) {
    # an older commit counts only while everything that is tested is the same in it
    git diff --quiet $c $Commit -- . $untested
    if ($LASTEXITCODE -eq 1) { break }
    if ($LASTEXITCODE) { throw "git diff failed." }

    # a pull request is tested merged with main, which is not the code of this commit
    $json = gh api "repos/$Repo/actions/workflows/ci.yml/runs?head_sha=$c&per_page=50"
    if ($LASTEXITCODE) { throw "The results of 'Build & test' could not be read." }
    $run = (($json -join "`n") | ConvertFrom-Json).workflow_runs | Where-Object { $_.event -ne "pull_request" } | Select-Object -First 1 # the newest one
    if (-not $run) { continue }
    if ($run.status -ne "completed") { throw "'Build & test' has not finished for $($c.Substring(0, 7)). Wait for it and start this again: $($run.html_url)" }
    if ($run.conclusion -eq "success") {
        Write-Host "'Build & test' passed for $($c.Substring(0, 7)): $($run.html_url)" -ForegroundColor Green
        return
    }
    # a newer push cancels the run before it
    if ($run.conclusion -eq "cancelled") { if (-not $cancelled) { $cancelled = $run.html_url }; continue }
    throw "'Build & test' did not pass for $($c.Substring(0, 7)) ($($run.conclusion)), so it cannot become stable: $($run.html_url)"
}
if ($cancelled) { throw "'Build & test' was cancelled for this code. Re-run it and start this again: $cancelled" }
throw "'Build & test' has not run for $($Commit.Substring(0, 7)). Run it (Actions > Build & test > Run workflow, choose the branch or tag of this commit) and start this again."
