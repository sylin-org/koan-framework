<#
.SYNOPSIS
  The Koan green ratchet — the single merge gate for the foundation-consolidation work.
  (Facet 0 of docs/architecture/foundation-consolidation-plan.md.)

.DESCRIPTION
  Runs the consolidation gate and fails if any leg fails:

    0.  Tools       dotnet tool restore      — pinned repository tools used by executable proofs.
    A.  Build       dotnet build Koan.sln   — framework + every dogfood sample
                    (the samples live in Koan.sln, so one build covers both).
    A'. Test        dotnet test per project  — runs every deterministic suite in its own host lifecycle
                    through a bounded parallel wave with per-host hang detection. Real provider
                    boundaries are owned by direct workflow checks. Skip with -SkipTests.
                    Every project emits a TRX; scripts/aggregate-test-evidence.ps1 merges them into
                    artifacts/ratchet/test-manifest.json with per-tier, per-project and aggregate
                    total/passed/failed/skipped/duration, the failing projects, and any project that
                    produced no readable TRX (what a hang looks like). The manifest is written before
                    the verdict, so a red run keeps its evidence. It never changes pass/fail.
    B.  Docs lint   scripts/docs-lint.ps1    — links / front-matter / anchors / terms.
                    Errors are fatal; warnings are not.
    B'. Public docs scripts/public-docs-lint.ps1 — current navigation boundary, retired
                    product vocabulary, canonical host lifetime, and ADR immutability.
    C.  Doc code    scripts/validate-code-examples.ps1 — compiles the C# blocks in the
                    INSTRUCTIONAL docs a change touches (diff-scoped vs -Base) that are
                    marked `<!-- validate -->` (OPT-IN: a block is compiled only when an
                    author asserts it is a complete, self-contained example; everything else
                    is prose-grade). Decision/design/proposal/archive docs are out of scope.
                    Use -FullDocs for the full-surface sweep. As of DX-0048 the
                    .claude/skills/ canonical-pattern blocks are in scope here too.
    D.  Skills lint scripts/skills-lint.ps1 -Strict — the DX-0048 skill contract:
                    dir==name, frontmatter (name/description), no version pins, and
                    link/card resolution + catalog parity (now fatal — H10 complete).
    F.  AOT lint    scripts/aot-lint.ps1     -- rejects MetadataToken, (dynamic), and any
                    MakeGenericMethod/MakeGenericType in src/ that is not on its reference-type-only
                    allowlist (ARCH-0150): constructs that compile, pass every suite on the JIT, and
                    break the published NativeAOT binary at runtime. Sites on its known-hazard list
                    (value-type closes awaiting a Principal ruling) warn instead of failing. A grep, not a proof -- the proof
                    is aot-verify.ps1. Its -SelfTest proves the reflective-generic rule still fires.
    G.  AOT verify  scripts/aot-verify.ps1 -Connectors Sqlite -- opt-in with -VerifyAot: publishes the
                    AotRelational fixture under NativeAOT for this host's RID and runs it.
    E.  Lockfile    scripts/compare-koan-lock.ps1 — composition-lockfile drift (P1.1): the build
                    regenerates each app's koan.lock.json; fail if one drifted uncommitted.
  Leg F greps for the constructs already known to break an AOT binary, so a reintroduction fails in
  the pull request that writes it. But ILC forbids things the JIT allows in ways no grep can enumerate,
  so only a publish-and-run can see a binary that fails to publish or dies on startup. That is
  `scripts/aot-verify.ps1`: the PR gate runs its Sqlite cell on every pull request, aot-verify.yml runs
  it daily, and -VerifyAot (Leg G) runs it here on demand -- a manual boundary alone is the status that
  let the previous AOT proof decay for five weeks (PMC-050).

  Exit code is 0 (GREEN) only when every run leg passes; otherwise 1 (RED).

.PARAMETER Base
  Git ref to diff instructional docs against for Leg C. Default: origin/main if present, else main.

.PARAMETER PublicRelease
  Build the exact public package identity and enable the release audit floor. Used by the dev release compiler.

.PARAMETER TestProjectConcurrency
  Maximum number of isolated test-project processes in flight. Zero selects the processor-count-derived default,
  capped at four. Set an explicit positive value only for a constrained or intentionally wider host.

.PARAMETER CoreOnly
  Run only the Unit and Composition tiers (KoanTier=Unit|Composition): no container, no nested build, no live
  service. This is the PR gate. Without it the run is certification: Unit + Composition + Contract + Delivery.
  Saturation and Live are never selected by either run. Each test project declares its tier with <KoanTestTier>
  (tests/Directory.Build.props stamps it as the KoanTier trait); see docs/initiatives/test-tiers/PROPOSAL.md.
  Ignored when -SkipTests is set.

.PARAMETER VerifyAot
  Opt in to Leg G: publish and run the NativeAOT floor cell (scripts/aot-verify.ps1 -Connectors Sqlite) for this
  host's runtime identifier. Minutes, not seconds, so it is a switch; the PR gate runs the same cell (ARCH-0150).

.EXAMPLE
  pwsh scripts/green-ratchet.ps1                 # full gate, diff-scoped doc-code vs main
  pwsh scripts/green-ratchet.ps1 -CoreOnly       # build + Docker-free core tests + lints
  pwsh scripts/green-ratchet.ps1 -SkipTests      # build + lints only (fast)
  pwsh scripts/green-ratchet.ps1 -FullDocs       # run the whole-surface doc-code sweep
  pwsh scripts/green-ratchet.ps1 -CoreOnly -VerifyAot  # ... plus the Sqlite NativeAOT publish-and-run cell
#>
param(
    [string]$Configuration = "Debug",
    [string]$Base = "",
    [switch]$SkipTests,
    [switch]$CoreOnly,
    [switch]$FullDocs,
    [switch]$PublicRelease,
    [switch]$VerifyAot,
    [ValidateRange(0, 16)]
    [int]$TestProjectConcurrency = 0
)

$ErrorActionPreference = 'Continue'
$root = (Resolve-Path "$PSScriptRoot/..").ProviderPath
# Certification policy: provider suites remain comprehensive and project-isolated; shared provider
# resources cannot make release evidence order-dependent, and an inactive host cannot retain the queue.
$testProjectMarker = 'Microsoft.NET.Test.Sdk'
# PMC-020: a run that only prints its evidence has none. A buffered or truncated supervising console
# cannot reconstruct aggregate counts afterwards, and the failing or hung project is exactly what gets
# lost first. Every project emits a TRX; one deterministic manifest aggregates them.
$ratchetEvidenceRoot = Join-Path $root 'artifacts/ratchet'
$ratchetTrxRoot = Join-Path $ratchetEvidenceRoot 'trx'
$ratchetTestManifest = Join-Path $ratchetEvidenceRoot 'test-manifest.json'
$testHostHangTimeout = '5m'
# Tier selection (TEST-0004). A VSTest trait filter (xunit.v3 through xunit.runner.visualstudio + Microsoft.NET.Test.Sdk)
# on KoanTier, the one vocabulary: certification runs Unit, Composition, Contract and Delivery; -CoreOnly (the PR gate)
# runs Unit and Composition. Saturation and Live have no entry here, so no ratchet run selects them.
$certificationTiers = @('Unit', 'Composition', 'Contract', 'Delivery')
$coreTiers = @('Unit', 'Composition')
$selectedTiers = if ($CoreOnly) { $coreTiers } else { $certificationTiers }
$testFilter = ($selectedTiers | ForEach-Object { "KoanTier=$_" }) -join '|'
# Koan.Packaging.Tests (Delivery) launches nested dotnet builds; it keeps one uncontended host after the project wave.
$packagingTestProject = 'Koan.Packaging.Tests.csproj'
$isolatedTestFilter = $testFilter
$effectiveTestProjectConcurrency = if ($TestProjectConcurrency -gt 0) {
    $TestProjectConcurrency
}
else {
    [Math]::Min(4, [Math]::Max(1, [Environment]::ProcessorCount))
}
Push-Location $root

$results = [ordered]@{}
function Invoke-Leg {
    param([string]$Name, [scriptblock]$Action)
    Write-Host "`n=== [ratchet] $Name ===" -ForegroundColor Cyan
    & $Action
    $ok = ($LASTEXITCODE -eq 0)
    $results[$Name] = $ok
    if ($ok) { Write-Host "[ratchet] $Name : PASS" -ForegroundColor Green }
    else { Write-Host "[ratchet] $Name : FAIL (exit $LASTEXITCODE)" -ForegroundColor Red }
}

try {
    if (-not $Base) {
        & git rev-parse --verify --quiet origin/main *> $null
        $Base = if ($LASTEXITCODE -eq 0) { 'origin/main' } else { 'main' }
    }
    Write-Host "[ratchet] config=$Configuration  docs-base=$Base  skipTests=$SkipTests  coreOnly=$CoreOnly  fullDocs=$FullDocs  publicRelease=$PublicRelease  verifyAot=$VerifyAot"
    Write-Host "[ratchet] test-project-isolation=one-process-per-project  test-project-concurrency=$effectiveTestProjectConcurrency  test-host-hang-timeout=$testHostHangTimeout"

    Invoke-Leg '0. tools' { & dotnet tool restore }

    Invoke-Leg 'A. build' {
        $arguments = @('build', "$root/Koan.sln", '-c', $Configuration, '--nologo')
        if ($PublicRelease) {
            $arguments += @(
                '-p:PublicRelease=true',
                '-p:NuGetAuditMode=all',
                '-p:NuGetAuditLevel=high',
                '-p:WarningsAsErrors=NU1903%3BNU1904'
            )
        }
        & dotnet @arguments
    }

    # E. Lockfile drift (P1.1) — the build regenerates each app's koan.lock.json; fail if one drifted
    # without being committed (composition changed but not recorded). Clean skip when none are tracked.
    Invoke-Leg 'E. lockfile' { & "$root/scripts/compare-koan-lock.ps1" }

    if (-not $SkipTests) {
        Invoke-Leg "A'. test" {
            # Every default host watches its appsettings files for change. Thousands of short-lived test hosts in
            # parallel exhaust the Linux inotify instance limit on a CI runner, and no spec edits a settings file
            # under a running host, so the standard .NET host switch turns the watchers off for the test processes.
            $env:DOTNET_hostBuilder__reloadConfigOnChange = 'false'

            $testProjects = @(
                Get-ChildItem -Path "$root/tests" -Recurse -Filter '*.csproj' -File |
                    Where-Object {
                        $projectXml = [System.IO.File]::ReadAllText($_.FullName)
                        $projectXml.Contains($testProjectMarker, [StringComparison]::Ordinal) -and
                            -not $projectXml.Contains('<IsTestProject>false</IsTestProject>', [StringComparison]::OrdinalIgnoreCase)
                    } |
                    Sort-Object FullName
            )

            Write-Host "[ratchet] tier selection: $testFilter  ($($testProjects.Count) test project(s); a project whose tier is not selected runs no test)"

            if ($testProjects.Count -eq 0) {
                Write-Error "No runnable test projects were discovered under '$root/tests'."
                $global:LASTEXITCODE = 1
                return
            }

            # Packaging tests launch their own dotnet build/run processes. Running that nested process tree inside
            # the outer wave made it 5-10x slower under CI contention, so keep the same suite complete but give it
            # one uncontended host after the ordinary project wave. It is a Delivery project, so -CoreOnly selects none
            # of its tests.
            # Fresh per run: a stale TRX from a previous run would silently attribute old counts to this one.
            if (Test-Path $ratchetTrxRoot) { Remove-Item -LiteralPath $ratchetTrxRoot -Recurse -Force }
            New-Item -ItemType Directory -Path $ratchetTrxRoot -Force | Out-Null
            $runStartedUtc = [DateTimeOffset]::UtcNow

            $isolatedTestProjects = @($testProjects | Where-Object Name -eq $packagingTestProject)
            $parallelTestProjects = @($testProjects | Where-Object Name -ne $packagingTestProject)
            Write-Host "[ratchet] runnable-test-projects=$($testProjects.Count)  parallel=$($parallelTestProjects.Count)  nested-process-isolated=$($isolatedTestProjects.Count)  concurrency=$effectiveTestProjectConcurrency"
            $testResults = @(
                $parallelTestProjects | ForEach-Object -Parallel {
                    $project = $_
                    $testRoot = $using:root
                    $configuration = $using:Configuration
                    $hangTimeout = $using:testHostHangTimeout
                    $filter = $using:testFilter
                    $relativeProject = [System.IO.Path]::GetRelativePath($testRoot, $project.FullName)
                    $trxRoot = $using:ratchetTrxRoot
                    $trxName = $relativeProject.Replace([char]92, '_').Replace('/', '_') + '.trx'
                    $startedUtc = [DateTimeOffset]::UtcNow
                    $timer = [System.Diagnostics.Stopwatch]::StartNew()
                    Write-Host "[ratchet] test-project started: $relativeProject"
                    $arguments = @(
                        'test', $project.FullName,
                        '-c', $configuration,
                        '--no-build',
                        '--nologo',
                        '--filter', $filter,
                        '--results-directory', $trxRoot,
                        '--logger', "trx;LogFileName=$trxName",
                        '--blame-hang-timeout', $hangTimeout,
                        '--blame-hang-dump-type', 'none'
                    )
                    $output = @(& dotnet @arguments 2>&1 | ForEach-Object { $_.ToString() })
                    $exitCode = $LASTEXITCODE
                    $timer.Stop()
                    $outputText = $output -join [Environment]::NewLine
                    $status = if ($exitCode -eq 0) { 'PASS' } else { 'FAIL' }
                    Write-Host ("`n=== [ratchet] test-project $status : $relativeProject ($([Math]::Round($timer.Elapsed.TotalSeconds, 1))s) ===`n$outputText")
                    $tier = (& dotnet msbuild $project.FullName -nologo -v:q -t:KoanTestTier_Resolve -getProperty:KoanTestTier 2>$null | Out-String).Trim()
                    [pscustomobject]@{
                        Project = $relativeProject
                        Tier = $tier
                        ExitCode = $exitCode
                        ElapsedSeconds = $timer.Elapsed.TotalSeconds
                        StartedUtc = $startedUtc
                        Trx = (Join-Path $trxRoot $trxName)
                        Lane = 'parallel'
                    }
                } -ThrottleLimit $effectiveTestProjectConcurrency

                $isolatedTestProjects | ForEach-Object {
                    $project = $_
                    $relativeProject = [System.IO.Path]::GetRelativePath($root, $project.FullName)
                    $trxName = $relativeProject.Replace([char]92, '_').Replace('/', '_') + '.trx'
                    $startedUtc = [DateTimeOffset]::UtcNow
                    $timer = [System.Diagnostics.Stopwatch]::StartNew()
                    Write-Host "[ratchet] nested-process test-project started in isolation: $relativeProject"
                    $arguments = @(
                        'test', $project.FullName,
                        '-c', $Configuration,
                        '--no-build',
                        '--nologo',
                        '--filter', $isolatedTestFilter,
                        '--results-directory', $ratchetTrxRoot,
                        '--logger', "trx;LogFileName=$trxName",
                        '--blame-hang-timeout', $testHostHangTimeout,
                        '--blame-hang-dump-type', 'none'
                    )
                    $output = @(& dotnet @arguments 2>&1 | ForEach-Object { $_.ToString() })
                    $exitCode = $LASTEXITCODE
                    $timer.Stop()
                    $outputText = $output -join [Environment]::NewLine
                    $status = if ($exitCode -eq 0) { 'PASS' } else { 'FAIL' }
                    Write-Host ("`n=== [ratchet] test-project $status : $relativeProject ($([Math]::Round($timer.Elapsed.TotalSeconds, 1))s) ===`n$outputText")
                    $tier = (& dotnet msbuild $project.FullName -nologo -v:q -t:KoanTestTier_Resolve -getProperty:KoanTestTier 2>$null | Out-String).Trim()
                    [pscustomobject]@{
                        Project = $relativeProject
                        Tier = $tier
                        ExitCode = $exitCode
                        ElapsedSeconds = $timer.Elapsed.TotalSeconds
                        StartedUtc = $startedUtc
                        Trx = (Join-Path $ratchetTrxRoot $trxName)
                        Lane = 'isolated'
                    }
                }
            )

            # Aggregate BEFORE deciding the verdict: evidence matters most on the run that failed, and a
            # manifest written only on success would be missing exactly when it is needed. The aggregator
            # is a separate script so its failure and evidence-gap paths can be exercised directly.
            $runRecordPath = Join-Path $ratchetEvidenceRoot 'test-run-records.json'
            New-Item -ItemType Directory -Path $ratchetEvidenceRoot -Force | Out-Null
            @($testResults | ForEach-Object {
                [ordered]@{
                    project        = $_.Project
                    lane           = $_.Lane
                    tier           = $_.Tier
                    exitCode       = $_.ExitCode
                    elapsedSeconds = $_.ElapsedSeconds
                    startedUtc     = $_.StartedUtc.ToString('o')
                    trx            = $_.Trx
                }
            }) | ConvertTo-Json -Depth 4 -AsArray | Set-Content -LiteralPath $runRecordPath -Encoding utf8

            & "$root/scripts/aggregate-test-evidence.ps1" `
                -RunRecordPath $runRecordPath `
                -OutputPath $ratchetTestManifest `
                -RepositoryRoot $root `
                -Configuration $Configuration `
                -Concurrency $effectiveTestProjectConcurrency `
                -HangTimeout $testHostHangTimeout `
                -StartedUtc $runStartedUtc.ToString('o') `
                -SelectedTiers $selectedTiers

            # Tier selection must not hide an empty project: report both kinds of zero-test project from the manifest.
            $zeroTests = (Get-Content -Raw -LiteralPath $ratchetTestManifest | ConvertFrom-Json).aggregate.zeroTestProjects
            $outsideTiers = @($zeroTests.outsideSelectedTiers)
            $ranNothing = @($zeroTests.selectedButRanNothing)
            Write-Host "[ratchet] zero-test projects outside the selected tiers ($($outsideTiers.Count), expected): $($outsideTiers -join ', ')"
            Write-Host "[ratchet] zero-test projects selected but ran nothing ($($ranNothing.Count), defect): $($ranNothing -join ', ')" `
                -ForegroundColor $(if ($ranNothing.Count -gt 0) { 'Red' } else { 'Green' })

            $failedProjects = @($testResults | Where-Object ExitCode -ne 0 | Sort-Object Project)
            Write-Host "`n[ratchet] test-project summary ($($testResults.Count) project(s))"
            foreach ($testResult in ($testResults | Sort-Object Project)) {
                $status = if ($testResult.ExitCode -eq 0) { 'PASS' } else { 'FAIL' }
                Write-Host ("  {0,-6} {1,8:N1}s  {2}" -f $status, $testResult.ElapsedSeconds, $testResult.Project) `
                    -ForegroundColor $(if ($testResult.ExitCode -eq 0) { 'Green' } else { 'Red' })
            }

            if ($failedProjects.Count -gt 0) {
                Write-Host "[ratchet] failed-test-projects=$($failedProjects.Count): $($failedProjects.Project -join ', ')" -ForegroundColor Red
                $global:LASTEXITCODE = 1
                return
            }
            if ($ranNothing.Count -gt 0) {
                Write-Host "[ratchet] selected-but-ran-nothing=$($ranNothing.Count): $($ranNothing -join ', ')" -ForegroundColor Red
                $global:LASTEXITCODE = 1
                return
            }
            $global:LASTEXITCODE = 0
        }
    }

    Invoke-Leg 'B. docs-lint' { & "$root/scripts/docs-lint.ps1" -Output list }
    Invoke-Leg "B'. public-docs" { & "$root/scripts/public-docs-lint.ps1" }

    if ($FullDocs) {
        Invoke-Leg 'C. doc-code (full)' { & "$root/scripts/validate-code-examples.ps1" -Full }
    }
    else {
        Invoke-Leg 'C. doc-code (diff)' { & "$root/scripts/validate-code-examples.ps1" -Base $Base }
    }

    # D. Skills lint (DX-0048) — skill contract: dir==name, frontmatter, version pins, link/card resolution.
    # -Strict (H10 complete): link/card resolution + catalog parity are now fatal, not warnings.
    Invoke-Leg 'D. skills-lint' { & "$root/scripts/skills-lint.ps1" -Strict }
    # F. The self-test first proves the reflective-generic rule still fires on an un-allowlisted site; a lint that
    # cannot fail is not a gate.
    Invoke-Leg 'F. aot-lint' {
        & "$root/scripts/aot-lint.ps1" -SelfTest
        if ($LASTEXITCODE -eq 0) { & "$root/scripts/aot-lint.ps1" }
    }

    # G. NativeAOT floor (ARCH-0150) -- opt-in: a publish is minutes. The RID follows this host so the same switch
    # works on a Windows workstation and a Linux runner; aot-verify.ps1 itself defaults to win-x64.
    if ($VerifyAot) {
        $aotRid = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
        Invoke-Leg 'G. aot-verify' {
            # aot-verify.ps1 runs under ErrorActionPreference=Stop and throws on toolchain problems; a throw must
            # fail this leg, not abort the remaining summary.
            try { & "$root/scripts/aot-verify.ps1" -Connectors Sqlite -Rid $aotRid }
            catch {
                Write-Host "[ratchet] aot-verify threw: $($_.Exception.Message)" -ForegroundColor Red
                $global:LASTEXITCODE = 1
            }
        }
    }

    Write-Host "`n=== [ratchet] summary ===" -ForegroundColor Cyan
    $failed = @()
    foreach ($k in $results.Keys) {
        $pass = $results[$k]
        Write-Host ("  {0,-22} {1}" -f $k, $(if ($pass) { 'PASS' } else { 'FAIL' })) -ForegroundColor $(if ($pass) { 'Green' } else { 'Red' })
        if (-not $pass) { $failed += $k }
    }

    if ($failed.Count -gt 0) {
        Write-Host "`n[ratchet] RED — $($failed.Count) leg(s) failed: $($failed -join ', ')" -ForegroundColor Red
        exit 1
    }
    Write-Host "`n[ratchet] GREEN — all legs passed." -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
