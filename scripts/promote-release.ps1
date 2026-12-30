<#
.SYNOPSIS
    Promotes a verified VisiBiS build to ./visibis.release/ and optionally merges the
    'testing' branch into 'main' (with an optional git tag) ready to push to GitHub.
.EXAMPLE
    .\scripts\promote-release.ps1
    Builds & tests and writes the clean release artifacts to ./visibis.release/ without changing git branches.
.EXAMPLE
    .\scripts\promote-release.ps1 -MergeToMain -TagVersion "1.0.0"
    Verifies clean git tree, merges 'testing' -> 'main', tags 'v1.0.0', and populates ./visibis.release/.
#>
[CmdletBinding()]
param(
    [Alias("MergeToMaster")]
    [switch]$MergeToMain,
    [string]$TagVersion = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$pluginProj = Join-Path $repoRoot "VisiBiS\VisiBiS.csproj"
$testsProj = Join-Path $repoRoot "VisiBiS.Tests\VisiBiS.Tests.csproj"
$releaseDir = Join-Path $repoRoot "visibis.release"

Push-Location $repoRoot
try {
    if ($MergeToMain) {
        $status = git status --porcelain
        if ($status) {
            throw "Working tree has uncommitted changes. Commit or stash on 'testing' before running -MergeToMain."
        }

        $currentBranch = (git rev-parse --abbrev-ref HEAD).Trim()
        if ($currentBranch -ne "testing") {
            throw "Expected to promote from branch 'testing', but current branch is '$currentBranch'."
        }
    }

    Write-Host "==> [1/3] Running full test suite (Release|x64)..." -ForegroundColor Cyan
    dotnet test --project $testsProj -c Release -p:Platform=x64
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed (exit code $LASTEXITCODE). Release promotion aborted."
    }

    Write-Host "==> [2/3] Building Release bundle..." -ForegroundColor Cyan
    dotnet build $pluginProj -c Release -p:Platform=x64
    if ($LASTEXITCODE -ne 0) {
        throw "Release build failed (exit code $LASTEXITCODE)."
    }

    if ($MergeToMain) {
        Write-Host "==> Merging 'testing' -> 'main'..." -ForegroundColor Cyan
        git checkout main
        if ($LASTEXITCODE -ne 0) { throw "Failed to checkout main." }

        git merge --no-ff testing -m "release: promote verified testing build to main"
        if ($LASTEXITCODE -ne 0) { throw "Merge failed. Resolve conflicts before retrying." }

        if (-not [string]::IsNullOrWhiteSpace($TagVersion)) {
            $tag = if ($TagVersion.StartsWith("v")) { $TagVersion } else { "v$TagVersion" }
            git tag -a $tag -m "VisiBiS $tag"
            if ($LASTEXITCODE -ne 0) { throw "Failed to create tag $tag." }
            Write-Host "Created git tag: $tag" -ForegroundColor Green
        }
    }

    Write-Host "==> [3/3] Populating visibis.release/..." -ForegroundColor Cyan
    $binRoot = Join-Path $repoRoot "VisiBiS\bin\x64\Release"
    $packagedDir = Join-Path $binRoot "VisiBiS"

    New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
    Get-ChildItem -Path $releaseDir -Force | Remove-Item -Recurse -Force

    foreach ($file in (Get-ChildItem -Path $binRoot -File | Where-Object { $_.Extension -in @(".dll", ".json") })) {
        Copy-Item -Path $file.FullName -Destination $releaseDir -Force
    }
    $latestZip = Join-Path $packagedDir "latest.zip"
    if (Test-Path $latestZip) {
        Copy-Item -Path $latestZip -Destination $releaseDir -Force
    }

    $branch = (git rev-parse --abbrev-ref HEAD 2>$null)
    $commit = (git rev-parse --short HEAD 2>$null)
    Set-Content -Path (Join-Path $releaseDir "BUILD_INFO.txt") -Value @(
        "Plugin: VisiBiS"
        "Channel: release"
        "Configuration: Release|x64"
        "Git Branch: $branch"
        "Git Commit: $commit"
        "Promoted At (UTC): $((Get-Date).ToUniversalTime().ToString('u'))"
    ) -Encoding UTF8

    Write-Host ""
    Write-Host "Release artifacts ready in: $releaseDir" -ForegroundColor Green
    Get-ChildItem $releaseDir | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
    if ($MergeToMain) {
        Write-Host "Push to GitHub to trigger the automated Release workflow: git push origin main --tags" -ForegroundColor Yellow
        git checkout testing
    }
}
finally {
    Pop-Location
}
