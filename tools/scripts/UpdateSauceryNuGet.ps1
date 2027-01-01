<#
.SYNOPSIS
    Builds Saucery.NuGet from source and reinstalls it as the global tool.

.DESCRIPTION
    Resolves the repository root relative to tools/scripts and packs into a
    temporary directory, leaving no local NuGet output in the repository.

.EXAMPLE
    .\tools\scripts\UpdateSauceryNuGet.ps1
#>

[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$ProjectFile = Join-Path $RepositoryRoot "src/Tools/NuGet/Saucery.NuGet/Saucery.NuGet.csproj"
if (-not (Test-Path -LiteralPath $ProjectFile -PathType Leaf)) {
    throw "Required project file not found: $ProjectFile. Place this script in the Saucery repository tools/scripts directory."
}

[xml]$project = Get-Content -LiteralPath $ProjectFile -Raw
$versionNode = $project.SelectSingleNode("//PackageVersion")
if ($null -eq $versionNode -or [string]::IsNullOrWhiteSpace($versionNode.InnerText)) {
    throw "PackageVersion is missing from $ProjectFile"
}
$version = $versionNode.InnerText.Trim()

$NupkgOutDir = Join-Path ([System.IO.Path]::GetTempPath()) ('saucery-nuget-local-' + [Guid]::NewGuid().ToString('N'))
New-Item -Path $NupkgOutDir -ItemType Directory -ErrorAction Stop | Out-Null

$locationPushed = $false
$installedSuccessfully = $false
try {
    Push-Location -LiteralPath $RepositoryRoot
    $locationPushed = $true

    dotnet pack $ProjectFile -c Release -o $NupkgOutDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet pack failed." }

    $packages = @(Get-ChildItem -LiteralPath $NupkgOutDir -Filter 'Saucery.NuGet.*.nupkg' -File |
        Where-Object { $_.Name -notlike '*.symbols.nupkg' })
    if ($packages.Count -ne 1) {
        throw "Expected exactly one Saucery.NuGet package in $NupkgOutDir"
    }

    Write-Information "Installing Saucery.NuGet $version from $NupkgOutDir"

    $installedTools = @(dotnet tool list --global)
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool list failed." }
    if ($installedTools -match '^\s*Saucery\.NuGet\s') {
        dotnet tool uninstall --global Saucery.NuGet
        if ($LASTEXITCODE -ne 0) { throw "dotnet tool uninstall failed." }
    }

    # Use only the fresh local package and bypass cached packages of the same version.
    dotnet tool install --global Saucery.NuGet --source $NupkgOutDir --no-cache --version $version
    if ($LASTEXITCODE -ne 0) { throw "dotnet tool install failed." }

    $installedSuccessfully = $true
    Write-Output "Done. saucery-nuget $version installed."
} finally {
    if ($locationPushed) { Pop-Location }
    if ($installedSuccessfully) {
        Remove-Item -LiteralPath $NupkgOutDir -Recurse -Force
    } else {
        Write-Warning "Local package directory retained for troubleshooting: $NupkgOutDir"
    }
}
