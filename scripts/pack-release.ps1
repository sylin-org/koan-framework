[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PlanPath,

    [Parameter(Mandatory)]
    [string] $OutputDirectory,

    [string] $PropsPath = '',

    [ValidateNotNullOrEmpty()]
    [string] $Configuration = 'Release'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Builds the solution ONCE in parallel with KoanReleaseVersionsProps, then packs only changed packages
# with --no-build (keeping content-only Templates separate because it lives outside Koan.sln).
# Unchanged packages are never packed so published bytes stay immutable on NuGet.

function Get-AbsolutePath([string] $Path) {
    if ([IO.Path]::IsPathFullyQualified($Path)) { return [IO.Path]::GetFullPath($Path) }
    return [IO.Path]::GetFullPath((Join-Path (Get-Location) $Path))
}

$repository = Split-Path -Parent $PSScriptRoot
$planFile = Get-AbsolutePath $PlanPath
$outputPath = Get-AbsolutePath $OutputDirectory
if (-not (Test-Path -LiteralPath $planFile -PathType Leaf)) {
    throw "Release plan '$planFile' does not exist."
}

$propsFile = if ([string]::IsNullOrWhiteSpace($PropsPath)) {
    Join-Path (Split-Path -Parent $planFile) 'package-versions.g.props'
} else {
    Get-AbsolutePath $PropsPath
}
if (-not (Test-Path -LiteralPath $propsFile -PathType Leaf)) {
    throw "Release versions props file '$propsFile' does not exist. Generate it via plan-release --props."
}

$plan = Get-Content -LiteralPath $planFile -Raw | ConvertFrom-Json
$selected = @(@($plan.packages) | Where-Object { $_.publish })

New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
$existing = @(Get-ChildItem -LiteralPath $outputPath -File | Where-Object { $_.Name -match '\.(s)?nupkg$' })
if ($existing.Count -ne 0) {
    throw "Output directory '$outputPath' already contains package artifacts."
}

if ($selected.Count -eq 0) {
    Write-Host 'PACK|NOTHING-TO-DO|no package changed since the published train'
    Write-Host 'PACK|PACKED|0'
    return
}

# Published packages must not ship with a known high or critical vulnerable dependency (NU1903, NU1904).
$auditArgs = [string[]]@(
    '-p:NuGetAudit=true',
    '-p:NuGetAuditMode=all',
    '-p:NuGetAuditLevel=high',
    '-p:WarningsAsErrors=NU1903%3BNU1904'
)

$hasSolutionProjects =@($selected | Where-Object { ([string]$_.projectPath).Replace('\', '/') -notmatch '^templates/' }).Count -gt 0
if ($hasSolutionProjects) {
    Write-Host "BUILD|Koan.sln|$Configuration"
    & dotnet build (Join-Path $repository 'Koan.sln') `
        --configuration $Configuration `
        "-p:PublicRelease=true" `
        "-p:KoanReleaseVersionsProps=$propsFile" `
        @auditArgs `
        --nologo
    if ($LASTEXITCODE -ne 0) {
        throw 'Solution build failed prior to release pack.'
    }
}

foreach ($package in $selected) {
    $packageId = [string]$package.packageId
    $relativeProject = ([string]$package.projectPath).Replace('\', '/')
    if ([string]::IsNullOrWhiteSpace($relativeProject)) {
        throw "Package '$packageId' has no projectPath."
    }

    $project = [IO.Path]::GetFullPath((Join-Path $repository $relativeProject))
    $repositoryPrefix = [IO.Path]::GetFullPath($repository).TrimEnd(
        [IO.Path]::DirectorySeparatorChar,
        [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $project.StartsWith($repositoryPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Project path '$relativeProject' for '$packageId' escapes the repository."
    }
    if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
        throw "Project '$relativeProject' for '$packageId' does not exist."
    }

    $packArgs = [Collections.Generic.List[string]]@(
        'pack', $project,
        '--configuration', $Configuration,
        '--output', $outputPath,
        '-p:PublicRelease=true',
        "-p:KoanReleaseVersionsProps=$propsFile",
        '--nologo'
    )
    $packArgs.AddRange($auditArgs)
    if ($relativeProject -notmatch '^templates/') {
        $packArgs.Add('--no-build')
    }

    Write-Host "PACK|$packageId|$($package.version)"
    & dotnet @packArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Packing '$packageId' failed."
    }

    $expected = Join-Path $outputPath "$packageId.$($package.version).nupkg"
    if (-not (Test-Path -LiteralPath $expected -PathType Leaf)) {
        throw "Packing '$packageId' did not produce '$([IO.Path]::GetFileName($expected))'."
    }
}

$produced = @(Get-ChildItem -LiteralPath $outputPath -File -Filter *.nupkg)
if ($produced.Count -ne $selected.Count) {
    throw "Feed contains $($produced.Count) packages; the plan selected $($selected.Count)."
}

Write-Host "PACK|PACKED|$($selected.Count)"
