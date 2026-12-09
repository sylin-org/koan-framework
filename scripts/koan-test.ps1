<#
.SYNOPSIS
  Unified tiered test runner for Koan core suites and adapter conformance matrices.

.DESCRIPTION
  Builds the solution once (unless -NoBuild) and executes one of the runs below, each selecting by the
  KoanTier trait (a test project declares <KoanTestTier>; see docs/initiatives/test-tiers/PROPOSAL.md):
  - fast:   the Unit and Composition tiers of the core suites (Koan.Core.Tests, Koan.Testing.Tests,
            Koan.Tests.Data.Core) directly in parallel alongside Docker-free Contract conformance.
  - verify: the Contract tier of every adapter conformance suite via weighted Docker slots.
  - scale:  the Saturation tier via weighted Docker slots. On demand only.
  - all:    Runs fast, verify, and scale sequentially from the same build.

.EXAMPLE
  pwsh scripts/koan-test.ps1 -Tier fast -NoBuild
  pwsh scripts/koan-test.ps1 -Tier verify -Plane record -DockerSlots 4
#>
[CmdletBinding()]
param(
    [ValidateSet('fast', 'verify', 'scale', 'all')][string]$Tier = 'fast',
    [ValidateSet('', 'record', 'vector')][string]$Plane = 'record',
    [ValidateRange(1, 16)][int]$DockerSlots = 4,
    [ValidateRange(1, 32)][int]$MaxParallel = 6,
    [string]$Configuration = 'Debug',
    [switch]$NoBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path "$PSScriptRoot/..").ProviderPath
if ($repoRoot -match '^[a-z]:\\') {
    $repoRoot = $repoRoot.Substring(0, 1).ToUpperInvariant() + $repoRoot.Substring(1)
}

Push-Location $repoRoot
$resultsRoot = Join-Path ([IO.Path]::GetTempPath()) ('koan-test-' + [guid]::NewGuid().ToString('n'))
New-Item -ItemType Directory -Path $resultsRoot -Force | Out-Null
$rootLock = [IO.File]::Open(
    (Join-Path $resultsRoot '.lock'),
    [IO.FileMode]::OpenOrCreate,
    [IO.FileAccess]::ReadWrite,
    [IO.FileShare]::Read)

try {
    $totalWatch = [System.Diagnostics.Stopwatch]::StartNew()

    if (-not $NoBuild) {
        Write-Host "[koan-test] Building Koan.sln ($Configuration)..." -ForegroundColor Cyan
        & dotnet build (Join-Path $repoRoot 'Koan.sln') --configuration $Configuration -v minimal | Out-Host
        if ($LASTEXITCODE -ne 0) { exit ([int]$LASTEXITCODE) }
    }

    function Resolve-TestsOutLayout([string]$SampleProjectPath) {
        $targetPath = (& dotnet msbuild $SampleProjectPath -nologo -getProperty:TargetPath "-p:Configuration=$Configuration" 2>$null | Select-Object -First 1)
        if (-not $targetPath) { return $null }
        $targetPath = $targetPath.Trim()
        $sampleName = [IO.Path]::GetFileNameWithoutExtension($SampleProjectPath)
        $pattern = "^(?<root>.+)[\\/]$([regex]::Escape($sampleName))[\\/]bin[\\/](?<cfg>[^\\/]+)[\\/](?<tfm>[^\\/]+)[\\/][^\\/]+\.dll$"
        $m = [regex]::Match($targetPath, $pattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
        if ($m.Success) {
            return [pscustomobject]@{
                TestsOutRoot  = $m.Groups['root'].Value
                Configuration = $m.Groups['cfg'].Value
                Tfm           = $m.Groups['tfm'].Value
            }
        }
        return $null
    }

    function Invoke-FastTier {
        $unitProjects = @(
            (Join-Path $repoRoot 'tests\Suites\Core\Koan.Core.Tests\Koan.Core.Tests.csproj'),
            (Join-Path $repoRoot 'tests\Suites\Testing\Koan.Testing.Tests\Koan.Testing.Tests.csproj'),
            (Join-Path $repoRoot 'tests\Suites\Data\Core\Koan.Tests.Data.Core\Koan.Tests.Data.Core.csproj')
        )
        $layout = Resolve-TestsOutLayout $unitProjects[0]
        $dotnetExe = (Get-Command dotnet).Source
        $running = New-Object System.Collections.Generic.List[object]

        foreach ($proj in $unitProjects) {
            $name = [IO.Path]::GetFileNameWithoutExtension($proj)
            $trxPath = Join-Path $resultsRoot "$name.trx"
            $exeLeaf = if ($IsWindows) { "$name.exe" } else { $name }
            $exePath = if ($layout) {
                Join-Path $layout.TestsOutRoot (Join-Path $name (Join-Path 'bin' (Join-Path $layout.Configuration (Join-Path $layout.Tfm $exeLeaf))))
            } else { $null }

            $psi = [System.Diagnostics.ProcessStartInfo]::new()
            $psi.WorkingDirectory = $repoRoot
            $psi.UseShellExecute = $false
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.CreateNoWindow = $true

            if ($exePath -and (Test-Path -LiteralPath $exePath)) {
                $psi.FileName = $exePath
                $isDirect = $true
                $cliArgs = @('-trx', $trxPath, '-noLogo', '-noColor', '-reporter', 'quiet', '-trait', 'KoanTier=Unit', '-trait', 'KoanTier=Composition')
            }
            else {
                $psi.FileName = $dotnetExe
                $isDirect = $false
                $cliArgs = @('test', $proj, '--configuration', $Configuration, '--no-build', '--filter', 'KoanTier=Unit|KoanTier=Composition', '--logger', "trx;LogFileName=$name.trx", '--results-directory', $resultsRoot)
            }
            foreach ($a in $cliArgs) { $psi.ArgumentList.Add($a) }

            $mode = if ($isDirect) { 'direct' } else { 'vstest' }
            Write-Host "[koan-test] start unit suite $name [$mode]" -ForegroundColor DarkGray
            $sw = [System.Diagnostics.Stopwatch]::StartNew()
            $proc = [System.Diagnostics.Process]::Start($psi)
            $running.Add([pscustomobject]@{
                    Name       = $name
                    IsDirect   = $isDirect
                    TrxPath    = $trxPath
                    Process    = $proc
                    StdoutTask = $proc.StandardOutput.ReadToEndAsync()
                    StderrTask = $proc.StandardError.ReadToEndAsync()
                    Watch      = $sw
                }) | Out-Null
        }

        Write-Host "[koan-test] running Docker-free conformance (verify tier)..." -ForegroundColor Cyan
        & pwsh (Join-Path $PSScriptRoot 'forge-verify.ps1') -DockerFree -Plane $Plane -Tier verify -Output table -Configuration $Configuration -DockerSlots $DockerSlots -MaxParallel $MaxParallel -NoBuild | Out-Host
        $forgeExit = [int]$LASTEXITCODE

        $unitSummaries = New-Object System.Collections.Generic.List[object]
        $unitExit = 0
        foreach ($r in $running) {
            $r.Process.WaitForExit()
            $r.Watch.Stop()
            $ec = $r.Process.ExitCode
            $procSeconds = try { ($r.Process.ExitTime - $r.Process.StartTime).TotalSeconds } catch { $r.Watch.Elapsed.TotalSeconds }
            $null = [System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]@($r.StdoutTask, $r.StderrTask), 2000)
            $r.Process.Dispose()

            $passed = 0; $failed = 0; $skipped = 0; $total = 0; $verdict = 'ERROR'
            if (Test-Path -LiteralPath $r.TrxPath) {
                [xml]$trx = Get-Content -LiteralPath $r.TrxPath -Raw
                $res = @(if ($trx.TestRun['Results']) { $trx.TestRun['Results'].ChildNodes | Where-Object { $_.LocalName -eq 'UnitTestResult' } })  # a crashed host writes a TRX with no Results element
                $outcomes = @($res | ForEach-Object { [string]$_.outcome })
                $passed = @($outcomes | Where-Object { $_ -eq 'Passed' }).Count
                $failed = @($outcomes | Where-Object { $_ -eq 'Failed' }).Count
                $skipped = @($outcomes | Where-Object { $_ -in @('NotExecuted', 'Skipped') }).Count
                $total = $outcomes.Count
                $verdict = if ($failed -gt 0) { 'RED' } elseif ($ec -notin @(0, 1) -or $total -eq 0) { 'ERROR' } else { 'GREEN' }
            }
            if ($verdict -eq 'ERROR' -and $unitExit -eq 0) { $unitExit = 3 }
            elseif ($verdict -eq 'RED' -and $unitExit -lt 1) { $unitExit = 1 }

            $unitSummaries.Add([pscustomobject]@{
                    Suite           = $r.Name
                    Passed          = $passed
                    Failed          = $failed
                    Skipped         = $skipped
                    Total           = $total
                    DurationSeconds = [Math]::Round($procSeconds, 1)
                    Verdict         = $verdict
                }) | Out-Null
        }

        Write-Host "[koan-test] Unit Suites:" -ForegroundColor Cyan
        $unitSummaries | Format-Table Suite, Passed, Failed, Skipped, Total, DurationSeconds, Verdict -AutoSize | Out-Host

        if ($unitExit -ne 0) { return [int]$unitExit }
        return [int]$forgeExit
    }

    function Invoke-ForgeTier([string]$ForgeTier) {
        Write-Host "[koan-test] Running conformance tier '$ForgeTier' (Plane=$Plane, DockerSlots=$DockerSlots, MaxParallel=$MaxParallel)..." -ForegroundColor Cyan
        & pwsh (Join-Path $PSScriptRoot 'forge-verify.ps1') -All -Plane $Plane -Tier $ForgeTier -Output table -Configuration $Configuration -DockerSlots $DockerSlots -MaxParallel $MaxParallel -NoBuild | Out-Host
        return [int]$LASTEXITCODE
    }

    [int]$finalExit = 0
    switch ($Tier) {
        'fast'   { $finalExit = Invoke-FastTier }
        'verify' { $finalExit = Invoke-ForgeTier 'verify' }
        'scale'  { $finalExit = Invoke-ForgeTier 'scale' }
        'all'    {
            $e1 = Invoke-FastTier
            $e2 = Invoke-ForgeTier 'verify'
            $e3 = Invoke-ForgeTier 'scale'
            $firstFail = @($e1, $e2, $e3 | Where-Object { $_ -ne 0 } | Select-Object -First 1)
            $finalExit = if ($firstFail.Count -gt 0) { [int]$firstFail[0] } else { 0 }
        }
    }

    $totalWatch.Stop()
    Write-Host ("TOTAL ELAPSED: {0:0.0}s (exit={1})" -f $totalWatch.Elapsed.TotalSeconds, $finalExit) -ForegroundColor White
    exit ([int]$finalExit)
}
finally {
    try { $rootLock.Dispose() } catch { }
    Pop-Location
    if (Test-Path -LiteralPath $resultsRoot) {
        Remove-Item -LiteralPath $resultsRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
