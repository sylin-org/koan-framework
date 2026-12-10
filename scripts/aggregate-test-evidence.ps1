<#
.SYNOPSIS
  Merge per-project run records and their TRX files into one deterministic test manifest (PMC-020).

.DESCRIPTION
  The ratchet's test leg prints a per-project summary, which a buffered or truncated supervising console
  cannot reconstruct afterwards — and the failing or hung project is exactly what gets lost first. This
  aggregator turns that transient output into one retained artifact.

  It is deliberately a separate script rather than an inline block, so the failure and evidence-gap paths
  can be exercised directly against crafted inputs instead of only on whichever run happens to be red.

  **It never decides the verdict.** The ratchet owns pass/fail from process exit codes; this script only
  describes what happened. An unreadable or absent TRX is recorded as an evidence gap, never reinterpreted
  as a passing or failing test.

.PARAMETER RunRecordPath
  JSON array written by the ratchet: project, lane, tier, exitCode, elapsedSeconds, startedUtc, trx. `tier` is the
  project's KoanTestTier; every test in the assembly inherits it as the KoanTier trait.

.PARAMETER SelectedTiers
  The KoanTier values the run selected. A readable-TRX project that executed zero tests is listed under
  aggregate.zeroTestProjects: `outsideSelectedTiers` when its tier is known and not selected (expected), and
  `selectedButRanNothing` otherwise (a defect: selected, or tier unknown, yet nothing executed). Empty means every
  tier was selected. Projects with no readable TRX stay in unreportedProjects.

.PARAMETER OutputPath
  Where to write the manifest.

.PARAMETER RepositoryRoot
  Root used to relativize paths, so a manifest produced locally and one produced in CI compare equal.
#>
param(
    [Parameter(Mandatory)][string]$RunRecordPath,
    [Parameter(Mandatory)][string]$OutputPath,
    [Parameter(Mandatory)][string]$RepositoryRoot,
    [string]$Configuration = 'Debug',
    [int]$Concurrency = 0,
    [string]$HangTimeout = '',
    [string]$StartedUtc = '',
    [string[]]$SelectedTiers = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $RunRecordPath)) {
    throw "Run-record file '$RunRecordPath' does not exist; the test leg must write it before aggregating."
}

$records = @(Get-Content -Raw -LiteralPath $RunRecordPath | ConvertFrom-Json)
$root = (Resolve-Path -LiteralPath $RepositoryRoot).Path

function ConvertTo-RepoRelative([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return '' }
    return ([System.IO.Path]::GetRelativePath($root, $path) -replace '\\', '/')
}

# Sorted by project path so two runs of the same set produce byte-identical ordering regardless of which
# host finished first. Completion order is recoverable from startedUtc + elapsedSeconds.
$projects = foreach ($record in ($records | Sort-Object project)) {
    $total = $null; $passed = $null; $failed = $null; $skipped = $null; $executed = $null
    $trxState = 'missing'
    $timings = @()

    if (-not [string]::IsNullOrWhiteSpace($record.trx) -and (Test-Path -LiteralPath $record.trx)) {
        try {
            [xml]$trx = Get-Content -Raw -LiteralPath $record.trx
            $counters = $trx.TestRun.ResultSummary.Counters
            $total = [int]$counters.total
            $executed = [int]$counters.executed
            $passed = [int]$counters.passed
            # Anything that did not pass but did run is a failure for reporting purposes; VSTest splits it
            # across four attributes and a manifest that only read 'failed' would under-report.
            $failed = [int]$counters.failed + [int]$counters.error + [int]$counters.timeout + [int]$counters.aborted
            $skipped = $total - $executed
            $trxState = ConvertTo-RepoRelative $record.trx
            # A test's tier is its project's tier, so each per-test duration is read with the record's project.
            $projectName = $record.project -replace '\\', '/'
            $timings = @($trx.TestRun.Results.UnitTestResult | Where-Object { $_ -and $_.duration } | ForEach-Object {
                [pscustomobject]@{
                    test    = [string]$_.testName
                    project = $projectName
                    seconds = [Math]::Round(([TimeSpan]::Parse([string]$_.duration)).TotalSeconds, 3)
                }
            })
        }
        catch {
            $trxState = 'unreadable'
        }
    }

    [pscustomobject]@{
        project        = ($record.project -replace '\\', '/')
        lane           = $record.lane
        tier           = $(if ($record.tier) { [string]$record.tier } else { 'Unclassified' })
        status         = $(if ($record.exitCode -eq 0) { 'PASS' } else { 'FAIL' })
        exitCode       = [int]$record.exitCode
        startedUtc     = $record.startedUtc
        elapsedSeconds = [Math]::Round([double]$record.elapsedSeconds, 3)
        total          = $total
        passed         = $passed
        failed         = $failed
        skipped        = $skipped
        executed       = $executed
        trx            = $trxState
        timings        = $timings
    }
}
$projects = @($projects)

# Measure-Object over an empty set yields no Sum property, which StrictMode turns into a throw.
function Get-Sum($items, [string]$name) {
    $sum = 0
    foreach ($item in @($items)) { if ($null -ne $item -and $null -ne $item.$name) { $sum += $item.$name } }
    return $sum
}

# Budgets are visible, not policed (TEST-0004): per tier, how many tests ran, how long they took in sum, and the
# ten slowest. The manifest never fails a run on a duration; an over-budget test is a review finding.
$tierOrder = @('Unit', 'Composition', 'Contract', 'Delivery', 'Saturation', 'Live', 'Unclassified')
$tiers = @(
    foreach ($tierName in $tierOrder) {
        $members = @($projects | Where-Object { $_.tier -eq $tierName })
        if ($members.Count -eq 0) { continue }
        $all = @($members | ForEach-Object { $_.timings } | Where-Object { $_ })
        $tierTests = [int](Get-Sum @($members | Where-Object { $null -ne $_.total }) 'total')
        [ordered]@{
            tier          = $tierName
            projects      = $members.Count
            tests         = $tierTests
            summedSeconds = [Math]::Round([double](Get-Sum $all 'seconds'), 3)
            slowest       = @($all | Sort-Object -Property seconds -Descending | Select-Object -First 10)
        }
    }
)
# Timings live in the tier report; the per-project rows stay one line each.
$projects = @($projects | Select-Object -ExcludeProperty timings)

function Measure-Column([string]$name) {
    $present = @($projects | Where-Object { $null -ne $_.$name })
    if ($present.Count -eq 0) { return 0 }
    return [int](Get-Sum $present $name)
}

# A project with no readable TRX did not finish reporting. A host killed by --blame-hang-timeout looks
# exactly like this, so name it rather than leaving a silent hole in the totals.
$unreported = @($projects | Where-Object { $_.trx -in @('missing', 'unreadable') } | ForEach-Object project)
$failedProjects = @($projects | Where-Object status -eq 'FAIL' | ForEach-Object project)

# A readable TRX with nothing executed is indistinguishable from a healthy run in the totals. Split it: the tier
# filter legitimately selects none of a project whose tier was not selected; any other empty project is a defect.
$zeroTest = @($projects | Where-Object { $null -ne $_.executed -and $_.executed -eq 0 })
$outsideSelectedTiers = @($zeroTest | Where-Object {
        $SelectedTiers.Count -gt 0 -and $_.tier -ne 'Unclassified' -and $_.tier -notin $SelectedTiers
    } | ForEach-Object project)
$selectedButRanNothing = @($zeroTest | Where-Object { $_.project -notin $outsideSelectedTiers } | ForEach-Object project)

$manifest = [ordered]@{
    schemaVersion = 2
    configuration = $Configuration
    startedUtc    = $StartedUtc
    completedUtc  = ([DateTimeOffset]::UtcNow).ToString('o')
    concurrency   = $Concurrency
    hangTimeout   = $HangTimeout
    aggregate     = [ordered]@{
        projects           = $projects.Count
        projectsFailed     = $failedProjects.Count
        total              = Measure-Column 'total'
        passed             = Measure-Column 'passed'
        failed             = Measure-Column 'failed'
        skipped            = Measure-Column 'skipped'
        elapsedSecondsSum  = [Math]::Round([double](Get-Sum $projects 'elapsedSeconds'), 3)
        failedProjects     = $failedProjects
        unreportedProjects = $unreported
        selectedTiers      = @($SelectedTiers)
        zeroTestProjects   = [ordered]@{
            outsideSelectedTiers  = $outsideSelectedTiers
            selectedButRanNothing = $selectedButRanNothing
        }
    }
    tiers         = $tiers
    projects      = $projects
}

$outputDirectory = Split-Path -Parent $OutputPath
if ($outputDirectory -and -not (Test-Path -LiteralPath $outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $OutputPath -Encoding utf8

$aggregate = $manifest.aggregate
# One line a truncated console can still carry out of a long run.
Write-Host ("[ratchet] TEST-AGGREGATE|projects={0}|projectsFailed={1}|total={2}|passed={3}|failed={4}|skipped={5}|manifest={6}" -f `
        $aggregate.projects, $aggregate.projectsFailed, $aggregate.total, $aggregate.passed, `
        $aggregate.failed, $aggregate.skipped, (ConvertTo-RepoRelative $OutputPath))

foreach ($tierReport in $tiers) {
    Write-Host ("[ratchet] TEST-TIER|{0}|projects={1}|tests={2}|seconds={3}" -f $tierReport.tier, $tierReport.projects, $tierReport.tests, $tierReport.summedSeconds)
    foreach ($slow in $tierReport.slowest) {
        Write-Host ("[ratchet]   slowest {0}s  {1}  ({2})" -f $slow.seconds, $slow.test, $slow.project)
    }
}

if ($failedProjects.Count -gt 0) {
    Write-Host "[ratchet] TEST-FAILED-PROJECTS|$($failedProjects -join ',')" -ForegroundColor Red
}
if ($unreported.Count -gt 0) {
    Write-Host "[ratchet] TEST-UNREPORTED-PROJECTS|$($unreported -join ',')" -ForegroundColor Yellow
}

if ($outsideSelectedTiers.Count -gt 0) {
    Write-Host "[ratchet] TEST-ZERO-OUTSIDE-SELECTED-TIERS|$($outsideSelectedTiers -join ',')"
}
if ($selectedButRanNothing.Count -gt 0) {
    Write-Host "[ratchet] TEST-ZERO-SELECTED-RAN-NOTHING|$($selectedButRanNothing -join ',')" -ForegroundColor Red
}

# Describing a failed run is a successful aggregation. The ratchet decides the verdict.
exit 0
