<#
.SYNOPSIS
  Runs the ordinary AODB provider suites selected by adapter name, tier, or environment.

.DESCRIPTION
  Discovers each concrete conformance class under tests/Suites/Data by its base type
  (DataAdapterConformance<*> or RelationalConformance<*> for record stores,
   VectorConformance<*> for vector stores) and each concrete saturation class by DataAdapterSaturation<*>
  (the adapter's Saturation project, TEST-0004),
  schedules selected suites with weighted Docker-slot concurrency (heaviest first) across isolated
  per-adapter results directories, and reports test outcomes from TRX. When -NoBuild is used and an
  adapter project builds an xUnit v3 executable, Forge runs the binary directly (skipping MSBuild
  and VSTest overhead). Forge is only a selector, scheduler, and reporter; conformance behavior
  remains in the shared TestKits and provider tests.

  Exit code: 0 = all passed; 1 = a test failed; 2 = one or more tests skipped; 3 = runner error.

.PARAMETER Tier
  Selects the test tier by its KoanTier trait (every test project declares <KoanTestTier>):
  - verify (default): the conformance classes, the shared kits and connector mechanics, whatever their tier except
    Saturation. An in-process adapter (Sqlite, InMemory, Json, DuckDb, SqliteVec) declares Composition and is found
    here by its class, not by its tier.
  - scale: the Saturation tier only, on demand: each adapter's Saturation project (DataAdapterSaturation<*>), and the
    jobs, identity and communication Saturation projects (every test of a Koan.<...>.Saturation project).
  - all: the conformance and saturation classes both, every method, whatever its tier.

.PARAMETER UseDotnetTest
  Forces execution through `dotnet test` / VSTest instead of running xUnit v3 executables directly.

.PARAMETER NoBuild
  Trusts existing test outputs. The caller owns their freshness and configuration. Without it, forge builds each
  selected project once, serially, before any run, so parallel runs never rebuild a shared dependency at once.

.PARAMETER DeadlineSeconds
  Per-adapter wall-clock timeout in seconds before the runner kills the test process tree
  (defaults to 300s for verify, 900s for scale/all).

.PARAMETER TestTimeoutSeconds
  Per-test hang timeout in seconds passed to vstest --blame-hang-timeout (clamped to DeadlineSeconds;
  defaults to 90s for verify, 420s for scale/all).

.PARAMETER DockerSlots
  Concurrent Docker slot budget. Docker-free targets use 0 slots, light containers use 1, and
  heavyweight containers use 2. Pass -DockerSlots 1 -MaxParallel 1 to run strictly serially.

.PARAMETER MaxParallel
  Maximum number of concurrent test processes (across Docker-free and Docker targets).

.PARAMETER NoRetry
  Disables the single automatic isolated retry when a concurrent Docker suite hits a runner error
  (R70 container startup/handshake contention safeguard).

.EXAMPLE
  pwsh scripts/forge-verify.ps1 -Adapter Mongo -Plane record -NoBuild
  pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -Output json -NoBuild
  pwsh scripts/forge-verify.ps1 -All -Plane record -Tier verify -DockerSlots 4 -NoBuild
#>
[CmdletBinding()]
param(
    [string]$Adapter,
    [ValidateSet('', 'record', 'vector', 'jobs', 'identity', 'communication')][string]$Plane = '',
    [switch]$All,
    [switch]$DockerFree,
    [ValidateSet('verify', 'scale', 'all')][string]$Tier = 'verify',
    [ValidateSet('table', 'json')][string]$Output = 'table',
    [string]$Configuration = 'Debug',
    [ValidateRange(1, 3600)][int]$DeadlineSeconds = 900,
    [ValidateRange(1, 3600)][int]$TestTimeoutSeconds = 420,
    [ValidateRange(1, 16)][int]$DockerSlots = 4,
    [ValidateRange(1, 32)][int]$MaxParallel = 6,
    [switch]$NoRetry,
    [switch]$UseDotnetTest,
    [switch]$NoBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not $PSBoundParameters.ContainsKey('DeadlineSeconds')) {
    $DeadlineSeconds = if ($Tier -eq 'verify') { 300 } else { 900 }
}
if (-not $PSBoundParameters.ContainsKey('TestTimeoutSeconds')) {
    $TestTimeoutSeconds = if ($Tier -eq 'verify') { 90 } else { 420 }
}

$resultsRoot = $null
Push-Location (Resolve-Path "$PSScriptRoot/..")
try {
    $repoRoot = (Get-Location).ProviderPath
    # Match tests/Directory.Build.props $([MSBuild]::StableStringHash('$(MSBuildThisFileDirectory.ToUpperInvariant())')).
    if ($repoRoot -match '^[a-z]:\\') {
        $repoRoot = $repoRoot.Substring(0, 1).ToUpperInvariant() + $repoRoot.Substring(1)
    }

    $dockerFreeTargets = @(
        'record/InMemory',
        'record/Json',
        'record/Sqlite',
        'record/DuckDb',
        'jobs/Sqlite',
        'identity/Sqlite',
        'vector/InMemory',
        'vector/SqliteVec'
    )
    $heavyDockerTargets = @(
        'record/Couchbase',
        'record/SqlServer',
        'record/Cockroach',
        'vector/ElasticSearch',
        'vector/OpenSearch',
        'vector/MongoAtlasVector',
        'vector/Milvus'
    )

    function Find-Project([IO.FileInfo]$Spec) {
        $directory = $Spec.Directory
        while ($directory) {
            $project = Get-ChildItem -LiteralPath $directory.FullName -Filter '*.csproj' -File |
                Select-Object -First 1
            if ($project) { return $project.FullName }
            $directory = $directory.Parent
        }
        $null
    }

    function Get-AdapterName([string]$ProjectPath, [string]$FallbackClass) {
        if ($ProjectPath) {
            $fileName = [IO.Path]::GetFileName($ProjectPath)
            if ($fileName -match '^Koan\.Data\.(?:Connector|VectorAdapterSurface)\.([A-Za-z0-9_]+)\.(?:Tests|Saturation)\.csproj$') {
                return $Matches[1]
            }
        }
        return $FallbackClass
    }

    function Get-RawWeight([string]$Key) {
        if ($Key -in $dockerFreeTargets) { return 0 }
        if ($Key -in $heavyDockerTargets) { return 2 }
        return 1
    }

    function Resolve-SharedTestsOutLayout([string]$SampleProjectPath, [string]$ConfigName) {
        if (-not $SampleProjectPath) { return $null }
        try {
            $targetPath = (& dotnet msbuild $SampleProjectPath -nologo -getProperty:TargetPath "-p:Configuration=$ConfigName" 2>$null | Select-Object -First 1)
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
        }
        catch { }
        return $null
    }

    function Resolve-DirectExecutable([string]$ProjectPath, $Layout) {
        if (-not $ProjectPath) { return $null }
        $projRaw = Get-Content -LiteralPath $ProjectPath -Raw
        if ($projRaw -notmatch '<OutputType>\s*Exe\s*</OutputType>') { return $null }

        $projName = [IO.Path]::GetFileNameWithoutExtension($ProjectPath)
        $exeLeaf = if ($IsWindows) { "$projName.exe" } else { $projName }

        if ($Layout) {
            $candidate = Join-Path $Layout.TestsOutRoot (Join-Path $projName (Join-Path 'bin' (Join-Path $Layout.Configuration (Join-Path $Layout.Tfm $exeLeaf))))
            if (Test-Path -LiteralPath $candidate) { return $candidate }
        }

        $projDir = [IO.Path]::GetDirectoryName($ProjectPath)
        $localCandidate = Join-Path $projDir (Join-Path 'bin' (Join-Path $Configuration (Join-Path 'net10.0' $exeLeaf)))
        if (Test-Path -LiteralPath $localCandidate) { return $localCandidate }

        return $null
    }

    $targets = @(
        Get-ChildItem -LiteralPath (Join-Path $repoRoot 'tests/Suites/Data') -Recurse -Filter '*.cs' -File |
            Where-Object {
                $_.FullName -notmatch '[\\/](?:bin|obj|_shared)[\\/]' -and
                $_.FullName -notmatch 'TestKit[\\/]'
            } |
            Sort-Object FullName |
            ForEach-Object {
                $raw = Get-Content -LiteralPath $_.FullName -Raw
                if ($raw -notmatch 'DataAdapterConformance<' -and $raw -notmatch 'RelationalConformance<' -and $raw -notmatch 'VectorConformance<' -and $raw -notmatch 'DataAdapterSaturation<') {
                    return
                }
                if ($raw -match '\babstract\s+class\b') {
                    return
                }
                $classMatch = [regex]::Match(
                    $raw,
                    '(?ms)\bclass\s+([A-Za-z0-9_]+)\s*(?:\([^)]*\))?\s*:\s*(DataAdapterConformance<|RelationalConformance<|VectorConformance<|DataAdapterSaturation<)'
                )
                if (-not $classMatch.Success) {
                    return
                }
                $nsMatch = [regex]::Match($raw, '(?m)^\s*namespace\s+([A-Za-z0-9_.]+)\s*[;{]')
                $className = $classMatch.Groups[1].Value
                $typeName = if ($nsMatch.Success) { "$($nsMatch.Groups[1].Value).$className" } else { $className }
                $isVector = $classMatch.Groups[2].Value.StartsWith('Vector', [StringComparison]::Ordinal)
                $isSaturation = $classMatch.Groups[2].Value.StartsWith('DataAdapterSaturation', [StringComparison]::Ordinal)
                $targetPlane = if ($isVector) { 'vector' } else { 'record' }
                $project = Find-Project $_
                $name = Get-AdapterName $project $className
                $key = "$targetPlane/$name"
                $rawWeight = Get-RawWeight $key
                $effectiveSlots = if ($rawWeight -eq 0) { 0 } else { [Math]::Min($rawWeight, $DockerSlots) }
                [pscustomobject]@{
                    Adapter       = $name
                    Plane         = $targetPlane
                    Key           = $key
                    TypeName      = $typeName
                    Saturation    = $isSaturation
                    Project       = $project
                    RawWeight     = $rawWeight
                    RequiredSlots = $effectiveSlots
                }
            }
    )

    # TEST-0004: the jobs, identity and communication Saturation projects hold no shared kit class to find by base type;
    # the whole project is the saturation run, so each is one target with no class filter.
    $otherSaturation = @(
        foreach ($area in @(
                @{ Plane = 'jobs'; Root = 'tests/Suites/Jobs' },
                @{ Plane = 'identity'; Root = 'tests/Suites/Integration/Identity' },
                @{ Plane = 'communication'; Root = 'tests/Suites/Communication' })) {
            $areaRoot = Join-Path $repoRoot $area.Root
            if (-not (Test-Path -LiteralPath $areaRoot)) { continue }
            Get-ChildItem -LiteralPath $areaRoot -Recurse -Filter '*.Saturation.csproj' -File |
                Where-Object { $_.FullName -notmatch '[\\/](?:bin|obj)[\\/]' } |
                Sort-Object FullName |
                ForEach-Object {
                    $adapterName = ($_.BaseName -replace '\.Saturation$', '') -replace '^.*\.', ''
                    $key = "$($area.Plane)/$adapterName"
                    $rawWeight = Get-RawWeight $key
                    [pscustomobject]@{
                        Adapter       = $adapterName
                        Plane         = $area.Plane
                        Key           = $key
                        TypeName      = $null
                        Saturation    = $true
                        Project       = $_.FullName
                        RawWeight     = $rawWeight
                        RequiredSlots = $(if ($rawWeight -eq 0) { 0 } else { [Math]::Min($rawWeight, $DockerSlots) })
                    }
                }
        })
    $targets = @($targets) + $otherSaturation

    # TEST-0004: verify runs the conformance classes (Contract), scale the saturation classes, all both.
    # `$_` inside a switch body is the switch value, not the pipeline item, so bind the target first.
    $selected = @($targets | Where-Object {
            $isSaturation = [bool]$_.Saturation
            switch ($Tier) {
                'scale' { $isSaturation }
                'all' { $true }
                default { -not $isSaturation }
            }
        })
    if ($DockerFree) {
        $selected = @($selected | Where-Object { $_.Key -in $dockerFreeTargets })
    }
    elseif ($Adapter) {
        $selected = @($selected | Where-Object { $_.Adapter -ieq $Adapter })
    }
    elseif (-not $All) {
        Write-Error 'Specify -Adapter <name> [-Plane record|vector], -DockerFree, or -All.'
        exit 3
    }

    if ($Plane -ne '') {
        $selected = @($selected | Where-Object { $_.Plane -eq $Plane })
    }

    if ($selected.Count -eq 0) {
        Write-Error 'No adapter conformance project matched the selection.'
        exit 3
    }

    # Build once, serially, before any run. Parallel `dotnet test` runs each build their shared dependencies; two at once
    # collide writing the same deps file (MSB4018). After this the runs reuse the build as `-NoBuild` would.
    if (-not $NoBuild) {
        $buildProjects = @($selected | Where-Object { $_.Project } | ForEach-Object { $_.Project } | Sort-Object -Unique)
        foreach ($buildProject in $buildProjects) {
            Write-Host "forge: build $buildProject" -ForegroundColor DarkGray
            & dotnet build $buildProject --configuration $Configuration -m -v q -nologo | Out-Host
            if ($LASTEXITCODE -ne 0) {
                Write-Error "forge: build failed for $buildProject"
                exit 3
            }
        }
        $NoBuild = [switch]::Present
    }

    $sharedLayout = $null
    if ($NoBuild -and -not $UseDotnetTest) {
        $firstWithProj = $selected | Where-Object { $_.Project } | Select-Object -First 1
        if ($firstWithProj) {
            $sharedLayout = Resolve-SharedTestsOutLayout $firstWithProj.Project $Configuration
        }
    }

    $resultsRoot = Join-Path ([IO.Path]::GetTempPath()) ('forge-verify-' + [guid]::NewGuid().ToString('n'))
    New-Item -ItemType Directory -Path $resultsRoot -Force | Out-Null
    $reports = New-Object System.Collections.Generic.List[object]
    $queue = New-Object System.Collections.Generic.List[object]

    $sortedSelected = @(
        $selected | Sort-Object @{ Expression = { $_.RawWeight }; Descending = $true }, @{ Expression = { $_.Key }; Descending = $false }
    )
    foreach ($target in $sortedSelected) {
        if (-not $target.Project) {
            $reports.Add([pscustomobject]@{
                    Adapter         = $target.Adapter
                    Plane           = $target.Plane
                    Verdict         = 'ERROR'
                    Passed          = 0
                    Failed          = 0
                    Skipped         = 0
                    Total           = 0
                    DurationSeconds = 0.0
                    Retried         = $false
                    FailedTests     = @()
                    Reason          = 'No project found beside the conformance spec.'
                }) | Out-Null
            continue
        }
        $directExe = if ($NoBuild -and -not $UseDotnetTest) { Resolve-DirectExecutable $target.Project $sharedLayout } else { $null }
        $queue.Add([pscustomobject]@{
                Target              = $target
                DirectExe           = $directExe
                RequiredSlots       = [int]$target.RequiredSlots
                Retried             = $false
                ExclusiveDocker     = $false
                HadConcurrentDocker = $false
            }) | Out-Null
    }

    $dotnetExe = (Get-Command dotnet).Source
    $effectiveTestTimeout = [Math]::Min($TestTimeoutSeconds, $DeadlineSeconds)
    $running = New-Object System.Collections.Generic.List[object]
    $usedDockerSlots = 0

    function Start-TargetRun($workItem) {
        $target = $workItem.Target
        $kind = if ($target.Saturation) { '-saturation' } else { '' }
        $targetResultsDir = Join-Path $resultsRoot "$($target.Plane)-$($target.Adapter)$kind"
        if (Test-Path -LiteralPath $targetResultsDir) {
            Remove-Item -LiteralPath $targetResultsDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        New-Item -ItemType Directory -Path $targetResultsDir -Force | Out-Null
        $lockStream = [IO.File]::Open(
            (Join-Path $targetResultsDir '.lock'),
            [IO.FileMode]::OpenOrCreate,
            [IO.FileAccess]::ReadWrite,
            [IO.FileShare]::Read)

        $trxName = "$($target.Plane)-$($target.Adapter)$kind.trx"
        $trxPath = Join-Path $targetResultsDir $trxName

        $psi = [System.Diagnostics.ProcessStartInfo]::new()
        $psi.WorkingDirectory = $repoRoot
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.CreateNoWindow = $true

        $isDirect = [bool]$workItem.DirectExe
        if ($isDirect) {
            $psi.FileName = $workItem.DirectExe
            $cliArgs = @(
                '-trx', $trxPath,
                '-longRunning', ([Math]::Min(30, $effectiveTestTimeout)).ToString(),
                '-noLogo',
                '-noColor',
                '-reporter', 'quiet'
            )
            if ($target.TypeName) { $cliArgs += @('-class', $target.TypeName) }
            if ($Tier -eq 'verify') {
                $cliArgs += @('-notrait', 'KoanTier=Saturation')
            }
            elseif ($Tier -eq 'scale') {
                $cliArgs += @('-trait', 'KoanTier=Saturation')
            }
        }
        else {
            $psi.FileName = $dotnetExe
            $filterParts = @()
            if ($target.TypeName) { $filterParts += "FullyQualifiedName~$($target.TypeName)." }
            if ($Tier -eq 'verify') {
                $filterParts += 'KoanTier!=Saturation'
            }
            elseif ($Tier -eq 'scale') {
                $filterParts += 'KoanTier=Saturation'
            }
            $vstestFilter = $filterParts -join '&'
            $cliArgs = @(
                'test',
                $target.Project,
                '--configuration', $Configuration,
                '--filter', $vstestFilter,
                '--logger', "trx;LogFileName=$trxName",
                '--results-directory', $targetResultsDir,
                '--blame-hang-timeout', "$($effectiveTestTimeout)s",
                '--blame-hang-dump-type', 'none'
            )
            if ($NoBuild) { $cliArgs += '--no-build' }
        }
        foreach ($arg in $cliArgs) { $psi.ArgumentList.Add($arg) }

        $modeLabel = if ($isDirect) { 'direct' } else { 'vstest' }
        $retrySuffix = if ($workItem.Retried) { ' [isolated retry]' } else { '' }
        Write-Host "forge: $($target.Key)$retrySuffix [$modeLabel] (slots=$($workItem.RequiredSlots))" -ForegroundColor DarkGray

        $startedAtLocal = [DateTime]::Now
        $proc = [System.Diagnostics.Process]::Start($psi)
        $stdoutTask = $proc.StandardOutput.ReadToEndAsync()
        $stderrTask = $proc.StandardError.ReadToEndAsync()

        [pscustomobject]@{
            WorkItem         = $workItem
            IsDirect         = $isDirect
            TargetResultsDir = $targetResultsDir
            LockStream       = $lockStream
            TrxPath          = $trxPath
            Process          = $proc
            StdoutTask       = $stdoutTask
            StderrTask       = $stderrTask
            StartedAtUtc     = [DateTime]::UtcNow
            StartedAtLocal   = $startedAtLocal
            TimedOut         = $false
        }
    }

    function Get-HungTestName([string]$TargetResultsDir) {
        $seqFiles = @(Get-ChildItem -LiteralPath $TargetResultsDir -Recurse -Filter 'Sequence_*.xml' -File -ErrorAction SilentlyContinue)
        foreach ($sf in $seqFiles) {
            try {
                [xml]$sx = Get-Content -LiteralPath $sf.FullName -Raw
                $incomplete = @($sx.TestSequence.Test | Where-Object { [string]$_.Completed -eq 'False' }) | Select-Object -First 1
                if ($incomplete) { return [string]$incomplete.Name }
            }
            catch { }
        }
        return $null
    }

    while ($queue.Count -gt 0 -or $running.Count -gt 0) {
        $launchedAny = $true
        while ($launchedAny -and $queue.Count -gt 0 -and $running.Count -lt $MaxParallel) {
            $launchedAny = $false
            for ($i = 0; $i -lt $queue.Count; $i++) {
                $cand = $queue[$i]
                $activeExclusive = @($running | Where-Object { $_.WorkItem.ExclusiveDocker -and $_.WorkItem.Target.RawWeight -gt 0 })
                if ($cand.Target.RawWeight -gt 0 -and $activeExclusive.Count -gt 0) {
                    continue
                }
                if ($cand.ExclusiveDocker -and (@($running | Where-Object { $_.WorkItem.Target.RawWeight -gt 0 }).Count -gt 0)) {
                    continue
                }
                if (($usedDockerSlots + $cand.RequiredSlots) -le $DockerSlots) {
                    $queue.RemoveAt($i)
                    $entry = Start-TargetRun $cand
                    $usedDockerSlots += $cand.RequiredSlots
                    $running.Add($entry) | Out-Null

                    $activeDocker = @($running | Where-Object { $_.WorkItem.Target.RawWeight -gt 0 })
                    if ($activeDocker.Count -ge 2) {
                        foreach ($d in $activeDocker) { $d.WorkItem.HadConcurrentDocker = $true }
                    }
                    $launchedAny = $true
                    break
                }
            }
        }

        if ($running.Count -eq 0) {
            continue
        }

        Start-Sleep -Milliseconds 250

        $now = [DateTime]::UtcNow
        for ($i = $running.Count - 1; $i -ge 0; $i--) {
            $r = $running[$i]
            $elapsed = ($now - $r.StartedAtUtc).TotalSeconds
            if (-not $r.Process.HasExited -and $elapsed -gt $DeadlineSeconds) {
                $r.TimedOut = $true
                try { $r.Process.Kill($true) } catch { }
            }

            if ($r.Process.HasExited) {
                $r.Process.WaitForExit()
                $exitCode = $r.Process.ExitCode
                $null = [System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]@($r.StdoutTask, $r.StderrTask), 2000)
                $stdout = if ($r.StdoutTask.IsCompleted) { $r.StdoutTask.Result } else { '' }
                $stderr = if ($r.StderrTask.IsCompleted) { $r.StderrTask.Result } else { '' }

                if ($r.TimedOut -or -not $r.StdoutTask.IsCompleted -or -not $r.StderrTask.IsCompleted) {
                    $asmName = [IO.Path]::GetFileNameWithoutExtension($r.WorkItem.Target.Project)
                    Get-Process -Name $asmName -ErrorAction SilentlyContinue |
                        Where-Object { $_.StartTime -ge $r.StartedAtLocal.AddSeconds(-2) } |
                        Stop-Process -Force -ErrorAction SilentlyContinue
                }
                $r.Process.Dispose()

                $durSeconds = [Math]::Round(([DateTime]::UtcNow - $r.StartedAtUtc).TotalSeconds, 1)
                $usedDockerSlots -= $r.WorkItem.RequiredSlots
                $running.RemoveAt($i)

                $workItem = $r.WorkItem
                $target = $workItem.Target
                $combinedLines = @((($stdout + "`n" + $stderr) -split '\r?\n') | Where-Object { $_ -ne $null -and $_.Trim() -ne '' })
                $combinedText = $combinedLines -join "`n"
                $hungTest = Get-HungTestName $r.TargetResultsDir
                if (-not $hungTest -and $r.TimedOut) {
                    $longLine = @($combinedLines | Where-Object { $_ -match '\[LONG RUNNING TEST\]' } | Select-Object -Last 1)
                    if ($longLine) { $hungTest = $longLine[0].Trim() }
                }
                $isHangAbort = [bool]$hungTest -or ($combinedText -match 'blame-hang|The active test run was aborted|Test Run Aborted|hang timeout')
                $hasTrx = Test-Path -LiteralPath $r.TrxPath
                if (-not $hasTrx) {
                    try { $r.LockStream.Dispose() } catch { }
                    $tail = (($combinedLines | Select-Object -Last 3) -join ' ').Trim()
                    if ($r.TimedOut) {
                        $reason = if ($hungTest) { "Adapter exceeded ${DeadlineSeconds}s deadline ($hungTest)" }
                            elseif ($tail) { "Adapter exceeded ${DeadlineSeconds}s deadline: $tail" }
                            else { "Adapter exceeded ${DeadlineSeconds}s deadline." }
                    }
                    elseif ($isHangAbort -and $hungTest) {
                        $reason = "Test hung past ${effectiveTestTimeout}s (--blame-hang-timeout): $hungTest"
                    }
                    else {
                        if (-not $tail) {
                            $tail = if ($NoBuild) { 'No current test output was found; build this project first.' }
                                else { 'The test host produced no console diagnostics.' }
                        }
                        $runnerLabel = if ($r.IsDirect) { 'test binary' } else { 'dotnet test' }
                        $reason = "$runnerLabel exited $exitCode without a TRX: $tail"
                    }

                    if ($target.RawWeight -gt 0 -and -not $r.TimedOut -and -not $isHangAbort -and $workItem.HadConcurrentDocker -and -not $NoRetry -and -not $workItem.Retried) {
                        if (Test-Path -LiteralPath $r.TargetResultsDir) {
                            Remove-Item -LiteralPath $r.TargetResultsDir -Recurse -Force -ErrorAction SilentlyContinue
                        }
                        $workItem.Retried = $true
                        $workItem.ExclusiveDocker = $true
                        $workItem.RequiredSlots = $DockerSlots
                        $queue.Add($workItem) | Out-Null
                        continue
                    }

                    $reports.Add([pscustomobject]@{
                            Adapter         = $target.Adapter
                            Plane           = $target.Plane
                            Verdict         = 'ERROR'
                            Passed          = 0
                            Failed          = 0
                            Skipped         = 0
                            Total           = 0
                            DurationSeconds = $durSeconds
                            Retried         = $workItem.Retried
                            FailedTests     = @()
                            Reason          = $reason
                        }) | Out-Null
                    continue
                }

                [xml]$trx = Get-Content -LiteralPath $r.TrxPath -Raw
                try { $r.LockStream.Dispose() } catch { }
                $results = @(if ($trx.TestRun['Results']) { $trx.TestRun['Results'].ChildNodes | Where-Object { $_.LocalName -eq 'UnitTestResult' } })  # a crashed host writes a TRX with no Results element
                $outcomes = @($results | ForEach-Object { [string]$_.outcome })
                $passed = @($outcomes | Where-Object { $_ -eq 'Passed' }).Count
                $failed = @($outcomes | Where-Object { $_ -eq 'Failed' }).Count
                $skipped = @($outcomes | Where-Object { $_ -in @('NotExecuted', 'Skipped') }).Count
                $unknown = @($outcomes | Where-Object { $_ -notin @('Passed', 'Failed', 'NotExecuted', 'Skipped') }).Count

                $badExit = if ($r.IsDirect) { ($exitCode -notin @(0, 1)) -or ($exitCode -eq 1 -and $failed -eq 0) } else { $exitCode -ne 0 }
                $verdict = if ($r.TimedOut -or $isHangAbort) { 'ERROR' }
                    elseif ($failed -gt 0) { 'RED' }
                    elseif ($badExit -or $outcomes.Count -eq 0 -or $unknown -gt 0) { 'ERROR' }
                    elseif ($skipped -gt 0) { 'INCONCLUSIVE' }
                    else { 'GREEN' }

                if ($target.RawWeight -gt 0 -and $verdict -eq 'ERROR' -and -not $r.TimedOut -and -not $isHangAbort -and $workItem.HadConcurrentDocker -and -not $NoRetry -and -not $workItem.Retried) {
                    if (Test-Path -LiteralPath $r.TargetResultsDir) {
                        Remove-Item -LiteralPath $r.TargetResultsDir -Recurse -Force -ErrorAction SilentlyContinue
                    }
                    $workItem.Retried = $true
                    $workItem.ExclusiveDocker = $true
                    $workItem.RequiredSlots = $DockerSlots
                    $queue.Add($workItem) | Out-Null
                    continue
                }

                $failedTests = @(
                    $results |
                        Where-Object { [string]$_.outcome -eq 'Failed' } |
                        ForEach-Object {
                            $rawMsg = [string]$_.Output.ErrorInfo.Message
                            $lines = @($rawMsg -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ }) | Select-Object -First 2
                            $joined = $lines -join ' | '
                            if ($joined.Length -gt 300) { $joined = $joined.Substring(0, 300) + '...' }
                            [pscustomobject]@{
                                Name    = [string]$_.testName
                                Message = $joined
                            }
                        }
                )
                $firstFailure = @($failedTests | ForEach-Object { $_.Message } | Where-Object { $_ }) | Select-Object -First 1
                $reason = if ($r.TimedOut) { "Adapter exceeded ${DeadlineSeconds}s deadline." }
                    elseif ($isHangAbort -and $hungTest) { "Test hung past ${effectiveTestTimeout}s (--blame-hang-timeout): $hungTest" }
                    elseif ($isHangAbort) { "Test run aborted by --blame-hang-timeout (${effectiveTestTimeout}s)." }
                    elseif ($failed -gt 0 -and $firstFailure) { $firstFailure }
                    elseif ($failed -gt 0) { "$failed tests failed; inspect the project test output." }
                    elseif ($badExit) { "Test runner exited $exitCode" }
                    elseif ($outcomes.Count -eq 0) { 'No tests were discovered.' }
                    elseif ($unknown -gt 0) { "$unknown test outcomes were unrecognized." }
                    else { '' }

                $reports.Add([pscustomobject]@{
                        Adapter         = $target.Adapter
                        Plane           = $target.Plane
                        Verdict         = $verdict
                        Passed          = $passed
                        Failed          = $failed
                        Skipped         = $skipped
                        Total           = $outcomes.Count
                        DurationSeconds = $durSeconds
                        Retried         = $workItem.Retried
                        FailedTests     = $failedTests
                        Reason          = $reason
                    }) | Out-Null
            }
        }
    }

    $sortedReports = @($reports | Sort-Object Plane, Adapter)
    $red = @($sortedReports | Where-Object Verdict -eq 'RED').Count
    $errors = @($sortedReports | Where-Object Verdict -eq 'ERROR').Count
    $inconclusive = @($sortedReports | Where-Object Verdict -eq 'INCONCLUSIVE').Count
    $green = @($sortedReports | Where-Object Verdict -eq 'GREEN').Count
    $verdict = if ($red -gt 0) { 'RED' }
        elseif ($errors -gt 0) { 'ERROR' }
        elseif ($inconclusive -gt 0) { 'INCONCLUSIVE' }
        else { 'GREEN' }

    if ($Output -eq 'json') {
        [pscustomobject]@{
            gate     = 'aodb-conformance'
            verdict  = $verdict
            summary  = [pscustomobject]@{
                tier         = $Tier
                adapters     = $sortedReports.Count
                green        = $green
                red          = $red
                inconclusive = $inconclusive
                errors       = $errors
            }
            adapters = $sortedReports
        } | ConvertTo-Json -Depth 5
    }
    else {
        $sortedReports | Format-Table Adapter, Plane, Passed, Failed, Skipped, DurationSeconds, Verdict, Reason -AutoSize
        Write-Host "FORGE $verdict tier=$Tier adapters=$($sortedReports.Count) green=$green red=$red inconclusive=$inconclusive errors=$errors"
    }

    if ($red -gt 0) { exit 1 }
    if ($errors -gt 0) { exit 3 }
    if ($inconclusive -gt 0) { exit 2 }
    exit 0
}
finally {
    Pop-Location
    if (Get-Variable -Name running -ErrorAction SilentlyContinue) {
        foreach ($entry in $running) {
            try { $entry.LockStream.Dispose() } catch { }
        }
    }
    if ($resultsRoot -and (Test-Path -LiteralPath $resultsRoot)) {
        Remove-Item -LiteralPath $resultsRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
