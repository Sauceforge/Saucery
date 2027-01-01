<#
.SYNOPSIS
    Runs saucery-nuget for each configured project in order.

.PARAMETER DryRun
    Pass --dry-run to saucery-nuget to preview changes without writing any files.

.EXAMPLE
    .\tools\scripts\Run-SauceryNuGetSync.ps1 -DryRun
#>

[CmdletBinding()]
param(
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$SolutionFile = Join-Path $RepositoryRoot "Saucery.slnx"
if (-not (Test-Path -LiteralPath $SolutionFile -PathType Leaf)) {
    throw "Required solution file not found: $SolutionFile. Place this script in the Saucery repository tools/scripts directory."
}

$dotnetTools = Join-Path (Join-Path ([System.Environment]::GetFolderPath("UserProfile")) ".dotnet") "tools"
$pathSeparator = [System.IO.Path]::PathSeparator
if (($env:PATH -split [regex]::Escape([string]$pathSeparator)) -notcontains $dotnetTools) {
    $env:PATH = "$dotnetTools$pathSeparator$env:PATH"
}

$toolExecutable = if ($env:OS -eq "Windows_NT") { "saucery-nuget.exe" } else { "saucery-nuget" }
$sauceryNuGet = Join-Path $dotnetTools $toolExecutable

function Invoke-SauceryNuGet([string[]]$passArgs) {
    Write-Information "=========================================================="
    Write-Information "Running saucery-nuget"
    Write-Information "Args: $passArgs"
    Write-Information "=========================================================="

    $allArgs = @("--solution", $SolutionFile) + $passArgs
    if ($DryRun) { $allArgs += "--dry-run" }

    Write-Information "Executing: $sauceryNuGet $allArgs"

    & $sauceryNuGet @allArgs
    if ($LASTEXITCODE -ne 0) { throw "saucery-nuget failed." }
}

Push-Location -LiteralPath $RepositoryRoot
try {
    if (-not (Test-Path -LiteralPath $sauceryNuGet -PathType Leaf)) {
        dotnet tool install --global Saucery.NuGet
        if ($LASTEXITCODE -ne 0) { throw "Failed to install Saucery.NuGet global tool." }
        if (-not (Test-Path -LiteralPath $sauceryNuGet -PathType Leaf)) {
            throw "Saucery.NuGet executable not found: $sauceryNuGet"
        }
    }

    Invoke-SauceryNuGet @("--project", "Saucery.Core", "--bump-own-version")
    Invoke-SauceryNuGet @("--project", "Saucery.TUnit", "--sync-with", "TUnit")
    Invoke-SauceryNuGet @("--project", "Saucery.XUnit3", "--sync-with", "xunit.v3")
    Invoke-SauceryNuGet @("--project", "Saucery.XUnit", "--sync-with", "Saucery.Core")
    Invoke-SauceryNuGet @("--project", "Saucery", "--sync-with", "NUnit")
    Invoke-SauceryNuGet @("--project", "Saucery.Playwright.NUnit", "--sync-with", "Saucery.Core")
    Invoke-SauceryNuGet @("--exclude-projects", "Saucery.Core", "Saucery.TUnit", "Saucery.XUnit3", "Saucery.XUnit", "Saucery", "Saucery.Playwright.NUnit")
    Invoke-SauceryNuGet @("--scan-unregistered")
} finally {
    Pop-Location
}
