<#
.SYNOPSIS
    Updates the actual Saucery repository in one Saucery.NuGet batch.
.DESCRIPTION
    Runs the local source project, not the globally installed NuGet tool.
    Preserves the original sync policies, processes opted-in registered and
    unregistered projects together, and bumps Saucery.NuGet's own package
    version when its effective dependencies change.
    Temporarily supplies the batch policies via the solution-level JSON file.
    Restores any existing configuration byte-for-byte after the invocation.
.PARAMETER DryRun
    Preview the plan without applying project or dependency version changes.
    The local tool may still be built, and the temporary configuration is
    written and restored.
.EXAMPLE
    .\tools\scripts\Run-SauceryNuGetSync-Batch.ps1 -DryRun
.EXAMPLE
    .\tools\scripts\Run-SauceryNuGetSync-Batch.ps1
#>
[CmdletBinding()]
param(
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepositoryRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$SolutionFile = Join-Path $RepositoryRoot 'Saucery.slnx'
$ToolProject = Join-Path $RepositoryRoot 'src/Tools/NuGet/Saucery.NuGet/Saucery.NuGet.csproj'
$CanonicalConfig = Join-Path $RepositoryRoot 'saucery.nuget.json'
$AlternateConfig = Join-Path $RepositoryRoot 'saucery-nuget.json'

foreach ($Path in @($SolutionFile, $ToolProject)) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Required file not found: $Path. Place this script in the Saucery repository tools/scripts directory."
    }
}
$Dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source

$HasCanonical = Test-Path -LiteralPath $CanonicalConfig
$HasAlternate = Test-Path -LiteralPath $AlternateConfig
if ($HasCanonical -and $HasAlternate) {
    throw 'Both saucery.nuget.json and saucery-nuget.json exist. Merge them before running.'
}
$ConfigPath = if ($HasAlternate) { $AlternateConfig } else { $CanonicalConfig }
$HadConfig = Test-Path -LiteralPath $ConfigPath -PathType Leaf
if ((Test-Path -LiteralPath $ConfigPath) -and -not $HadConfig) {
    throw "Configuration path is not a file: $ConfigPath"
}

# These seven policies replace the old sequential calls. All other opted-in
# projects remain dependencies-only. Do not globally exclude the projects
# which were excluded only from the old seventh invocation.
$Policies = @(
    [ordered]@{ project = 'Saucery.Core'; bumpOwnVersion = $true; versionSegment = 'patch' }
    [ordered]@{ project = 'Saucery.TUnit'; syncWith = 'TUnit' }
    [ordered]@{ project = 'Saucery.XUnit3'; syncWith = 'xunit.v3' }
    [ordered]@{ project = 'Saucery.XUnit'; syncWith = 'Saucery.Core' }
    [ordered]@{ project = 'Saucery'; syncWith = 'NUnit' }
    [ordered]@{ project = 'Saucery.Playwright.NUnit'; syncWith = 'Saucery.Core' }
    [ordered]@{ project = 'Saucery.NuGet'; bumpOwnVersion = $true; versionSegment = 'patch' }
)

# Read the existing configuration without losing global package exclusions.
# Preserve the original bytes separately so the original file is restored
# exactly, regardless of JSON formatting or encoding.
$OriginalBytes = $null
$BackupPath = $null
if ($HadConfig) {
    $OriginalBytes = [System.IO.File]::ReadAllBytes($ConfigPath)
    $Config = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($ConfigPath))
    if ($null -eq $Config -or $Config -isnot [pscustomobject]) {
        throw "Expected a JSON object in $ConfigPath"
    }
} else {
    $Config = [pscustomobject]@{ excludePackages = @() }
}
if ($null -eq $Config.PSObject.Properties['excludePackages']) {
    $Config | Add-Member -NotePropertyName 'excludePackages' -NotePropertyValue @()
} elseif ($null -eq $Config.excludePackages -or $Config.excludePackages -isnot [array]) {
    throw "excludePackages must be a JSON array in $ConfigPath"
}
# The script defines the complete version-policy set for this run.
# Existing custom policies, if any, are restored afterwards.
$Config | Add-Member -NotePropertyName 'projects' -NotePropertyValue $Policies -Force
$Config | Add-Member -NotePropertyName 'scanUnregistered' -NotePropertyValue $true -Force
$Json = ConvertTo-Json -InputObject $Config -Depth 100
$Utf8 = New-Object System.Text.UTF8Encoding($false)
$TemporaryBytes = $Utf8.GetBytes($Json + [Environment]::NewLine)

Write-Output '=========================================================='
Write-Output 'Saucery.NuGet - Discover -> Plan -> Attribute -> Validate -> Apply'
Write-Output "Solution: $SolutionFile"
Write-Output "Local project: $ToolProject"
Write-Output "Dry run: $($DryRun.IsPresent)"
Write-Output 'Prerelease: stable only'
Write-Output 'Processing: all opted-in registered and unregistered projects'
Write-Output 'Version policies: Saucery.Core and Saucery.NuGet patch; five sync policies'
Write-Output '=========================================================='

$ConfigWriteStarted = $false
$ConfigWriteCompleted = $false
$LocationPushed = $false
try {
    # A persistent recovery copy outside the repository survives interruption.
    if ($HadConfig) {
        $BackupPath = Join-Path ([System.IO.Path]::GetTempPath()) ('saucery-nuget-config-' + [Guid]::NewGuid().ToString('N') + '.bak')
        [System.IO.File]::WriteAllBytes($BackupPath, $OriginalBytes)
        Write-Output "Configuration recovery backup: $BackupPath"
        $CurrentHash = (Get-FileHash -LiteralPath $ConfigPath -Algorithm SHA256).Hash
        $BackupHash = (Get-FileHash -LiteralPath $BackupPath -Algorithm SHA256).Hash
        if ($CurrentHash -ne $BackupHash) {
            throw "Configuration changed while preparing the batch: $ConfigPath"
        }
    } elseif (Test-Path -LiteralPath $ConfigPath) {
        throw "Configuration appeared while preparing the batch: $ConfigPath"
    }
    $ConfigWriteStarted = $true
    [System.IO.File]::WriteAllBytes($ConfigPath, $TemporaryBytes)
    $ConfigWriteCompleted = $true
    $TemporaryHash = (Get-FileHash -LiteralPath $ConfigPath -Algorithm SHA256).Hash

    Push-Location -LiteralPath $RepositoryRoot
    $LocationPushed = $true
    $RunArgs = @(
        'run', '--project', $ToolProject,
        '--configuration', 'Release',
        '--framework', 'net11.0',
        '--no-launch-profile', '--',
        '--solution', $SolutionFile, '--batch'
    )
    if ($DryRun) { $RunArgs += '--dry-run' }

    # One update invocation, built directly from the current source.
    & $Dotnet @RunArgs
    $ExitCode = $LASTEXITCODE
    if ($ExitCode -ne 0) {
        throw "Saucery.NuGet batch failed (exit code $ExitCode)."
    }
} finally {
    if ($LocationPushed) { Pop-Location }
    if ($ConfigWriteStarted) {
        # Avoid clobbering a concurrent edit if someone changed the config.
        if ($ConfigWriteCompleted) {
            if (-not (Test-Path -LiteralPath $ConfigPath -PathType Leaf)) {
                throw "Batch configuration disappeared. Original recovery backup: $BackupPath"
            }
            $CurrentHash = (Get-FileHash -LiteralPath $ConfigPath -Algorithm SHA256).Hash
            if ($CurrentHash -ne $TemporaryHash) {
                throw "Batch configuration was modified externally; not overwriting it. Original recovery backup: $BackupPath"
            }
        }
        if ($HadConfig) {
            [System.IO.File]::WriteAllBytes($ConfigPath, $OriginalBytes)
        } elseif (Test-Path -LiteralPath $ConfigPath -PathType Leaf) {
            Remove-Item -LiteralPath $ConfigPath -Force
        }
    }
    if ($null -ne $BackupPath -and (Test-Path -LiteralPath $BackupPath -PathType Leaf)) {
        Remove-Item -LiteralPath $BackupPath -Force
    }
}

if ($DryRun) {
    Write-Output 'Batch preview completed. No dependency or project version changes applied.'
} else {
    Write-Output 'Batch update completed successfully.'
}
