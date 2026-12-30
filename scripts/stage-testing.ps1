<#
.SYNOPSIS
    Runs all VisiBiS unit tests, builds the plugin, and stages the full ready-to-load
    Dalamud plugin bundle into ./visibis.testing/ for local in-game testing.
#>
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$slnPath = Join-Path $repoRoot "VisiBiS.sln"
$pluginProj = Join-Path $repoRoot "VisiBiS\VisiBiS.csproj"
$testsProj = Join-Path $repoRoot "VisiBiS.Tests\VisiBiS.Tests.csproj"
$stagingDir = Join-Path $repoRoot "visibis.testing"

Push-Location $repoRoot
try {
    Write-Host "==> [1/3] Running VisiBiS unit tests..." -ForegroundColor Cyan
    dotnet test --project $testsProj -c $Configuration -p:Platform=x64
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed (exit code $LASTEXITCODE). Aborting staging."
    }

    Write-Host "==> [2/3] Building VisiBiS ($Configuration|x64)..." -ForegroundColor Cyan
    dotnet build $pluginProj -c $Configuration -p:Platform=x64
    if ($LASTEXITCODE -ne 0) {
        throw "Plugin build failed (exit code $LASTEXITCODE). Aborting staging."
    }

    Write-Host "==> [3/3] Staging full Dalamud test bundle into visibis.testing/..." -ForegroundColor Cyan
    $binRoot = Join-Path $repoRoot "VisiBiS\bin\x64\$Configuration"
    $packagedDir = Join-Path $binRoot "VisiBiS"

    if (-not (Test-Path (Join-Path $binRoot "VisiBiS.dll"))) {
        throw "Expected build output not found at $binRoot\VisiBiS.dll"
    }

    New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null

    # Copy all compiled runtime files (DLLs, manifest JSON, deps.json, optional PDBs) plus latest.zip.
    # Overwriting in-place works smoothly with Dalamud's hot-reloader when VisiBiS.dll is already loaded.
    $filesToCopy = Get-ChildItem -Path $binRoot -File | Where-Object {
        $_.Extension -in @(".dll", ".json", ".pdb")
    }
    foreach ($file in $filesToCopy) {
        Copy-Item -Path $file.FullName -Destination $stagingDir -Force
    }

    $latestZip = Join-Path $packagedDir "latest.zip"
    if (Test-Path $latestZip) {
        Copy-Item -Path $latestZip -Destination $stagingDir -Force
    }

    # Record build metadata so you always know which branch/commit is loaded in-game
    $branch = (git rev-parse --abbrev-ref HEAD 2>$null)
    $commit = (git rev-parse --short HEAD 2>$null)
    $dirty = if (git status --porcelain 2>$null) { "dirty" } else { "clean" }
    $info = @(
        "Plugin: VisiBiS"
        "Channel: testing"
        "Configuration: $Configuration|x64"
        "Git Branch: $branch"
        "Git Commit: $commit ($dirty)"
        "Staged At (UTC): $((Get-Date).ToUniversalTime().ToString('u'))"
    )
    Set-Content -Path (Join-Path $stagingDir "BUILD_INFO.txt") -Value $info -Encoding UTF8

    Write-Host ""
    Write-Host "Staged successfully to: $stagingDir" -ForegroundColor Green
    Get-ChildItem $stagingDir | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
    $dllPath = Join-Path $stagingDir "VisiBiS.dll"
    Write-Host "In FFXIV: /xlsettings -> Experimental -> Dev Plugin Locations -> Select '$dllPath'" -ForegroundColor Yellow
}
finally {
    Pop-Location
}
