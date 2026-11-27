[CmdletBinding()]
param(
    [string] $InventoryPath = '',

    [Parameter(Mandatory)]
    [string] $OutputPath,

    [string] $PropsPath = '',

    [string] $MarkdownPath = '',

    [string] $HeadSha = '',

    [switch] $Offline
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-CallerPath([string] $Path) {
    if ([IO.Path]::IsPathFullyQualified($Path)) { return [IO.Path]::GetFullPath($Path) }
    return [IO.Path]::GetFullPath((Join-Path (Get-Location) $Path))
}

$repository = Split-Path -Parent $PSScriptRoot
$outputFile = Resolve-CallerPath $OutputPath
$propsFile = if ([string]::IsNullOrWhiteSpace($PropsPath)) {
    Join-Path (Split-Path -Parent $outputFile) 'package-versions.g.props'
} else {
    Resolve-CallerPath $PropsPath
}

$arguments = [Collections.Generic.List[string]]@(
    'run', '--project', (Join-Path $repository 'tools/Koan.Packaging/Koan.Packaging.csproj'),
    '--', 'plan-release',
    '--output', $outputFile,
    '--props', $propsFile
)

if (-not [string]::IsNullOrWhiteSpace($InventoryPath)) {
    $arguments.Add('--inventory')
    $arguments.Add((Resolve-CallerPath $InventoryPath))
}
if (-not [string]::IsNullOrWhiteSpace($MarkdownPath)) {
    $arguments.Add('--markdown')
    $arguments.Add((Resolve-CallerPath $MarkdownPath))
}
if (-not [string]::IsNullOrWhiteSpace($HeadSha)) {
    $arguments.Add('--head-sha')
    $arguments.Add($HeadSha)
}
if ($Offline) {
    $arguments.Add('--offline')
}

& dotnet @arguments
if ($LASTEXITCODE -ne 0) {
    throw "Release planning failed with exit code $LASTEXITCODE."
}
