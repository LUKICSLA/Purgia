# Picks the nightly that becomes stable (used by .github/workflows/promote.yml) and checks that it can.
# Returns: Tag, Commit, Version (stable version number), Previous (newest stable tag)
param(
    # e.g. v1.0.11-nightly.20261224.15; empty = the newest published nightly
    [string]$Tag
)
$ErrorActionPreference = "Stop"

if (-not $Tag) {
    # gh lists the newest first; drafts are builds that did not finish
    $Tag = gh release list --limit 100 --json tagName,isDraft --jq '.[] | select(.isDraft | not) | .tagName' |
        Where-Object { $_ -match '-nightly\.' } | Select-Object -First 1
    if ($LASTEXITCODE) { throw "The list of releases could not be read." }
    if (-not $Tag) { throw "There is no published nightly to promote." }
}
if ($Tag -notmatch '^v(\d+\.\d+\.\d+)-nightly\.') { throw "$Tag is not a nightly tag (expected e.g. v1.0.11-nightly.20261224.15)." }
$version = [version]$Matches[1]

$commit = git rev-parse --verify --quiet "refs/tags/$Tag^{commit}"
if ($LASTEXITCODE -or -not $commit) { throw "Tag $Tag does not exist. Only the last nightlies are kept." }
git merge-base --is-ancestor $commit origin/main
if ($LASTEXITCODE) { throw "$Tag was not built from main." }

$previous = git tag --list "v*" | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Substring(1) } -Descending | Select-Object -First 1
if ($previous) {
    $stable = git rev-parse "refs/tags/$previous^{commit}"
    if ($stable -eq $commit) { throw "$Tag is already stable - it is the same commit as $previous." }
    # otherwise people would lose changes they already have
    git merge-base --is-ancestor $stable $commit
    if ($LASTEXITCODE) { throw "$previous contains changes that $Tag does not have. Run the Nightly workflow first and promote the new nightly." }
    # a stable version was released by hand in the meantime
    $newest = [version]$previous.Substring(1)
    if ($version -le $newest) { $version = [version]::new($newest.Major, $newest.Minor, $newest.Build + 1) }
}

[pscustomobject]@{ Tag = $Tag; Commit = $commit; Version = "$version"; Previous = $previous }
