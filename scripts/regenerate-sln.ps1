[CmdletBinding()]
param(
    [string]$Solution = "Koan.sln"
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path -Path (Join-Path $PSScriptRoot "..")).ProviderPath
$solutionPath = Join-Path $repoRoot $Solution

Push-Location $repoRoot
try {
    $listed = @(dotnet sln $solutionPath list | Select-Object -Skip 2 | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $missing = @($listed | Where-Object { -not (Test-Path (Join-Path $repoRoot $_)) })
    if ($missing.Count -gt 0) {
        Write-Host "Removing $($missing.Count) missing project(s) from $Solution..." -ForegroundColor Yellow
        dotnet sln $solutionPath remove @missing
    }
    Write-Host "Verified $Solution ($($listed.Count - $missing.Count) active projects)." -ForegroundColor Green
}
finally {
    Pop-Location
}
