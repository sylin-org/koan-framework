<#
.SYNOPSIS
  Opt-in live verification of the hosted AI connectors (OpenAI, Anthropic, Gemini, GLM) against the real providers.
.DESCRIPTION
  The second tier of Koan AI certification. The first tier (hermetic wire suites under tests/Suites/AI/Connectors)
  runs on every ratchet and needs no key. This script runs only the [Trait("Category","LiveAi")] cells, one provider
  at a time, each with a one-line prompt and a tiny output budget (at most 64 output tokens).

  What it does:
    1. Loads KEY=VALUE lines from the env file (default local/.env.ai) into this process. Blank lines and lines that
       start with # are ignored; an optional leading "export " and one pair of surrounding quotes are stripped. A
       variable that is already set in the process is not overwritten. Values are never printed.
    2. Refuses to run when the env file exists but git does not ignore it ('git check-ignore -q'), so a key can
       never sit in a committable file.
    3. Detects which providers are ready and prints provider -> ready/skipped (never a key, never its length).
         OpenAI     OPENAI_API_KEY
         Anthropic  ANTHROPIC_API_KEY
         Gemini     GEMINI_API_KEY or GOOGLE_API_KEY
         GLM        GLM_API_KEY or ZHIPU_API_KEY   (international endpoint: set Koan__Ai__Glm__BaseUrl=https://api.z.ai/api/paas/v4)
       When no provider is ready it prints how to supply keys and exits 0.
    4. Sets KOAN_AI_LIVE=1 and runs, sequentially, 'dotnet test <project> -p:NuGetAudit=false --nologo --filter
       "Category=LiveAi..."' for every ready provider. The OpenAI test project holds both the OpenAI and the GLM
       cells, so a provider name filter narrows each run. Output goes to artifacts/ai-live/<provider>.log.
    5. Parses the 'KOAN_AI_LIVE_RECEIPT {json}' lines the cells print and ends with a table of provider, operation,
       model, latencyMs, tokensIn, tokensOut, result. Exit code is non-zero when any ready provider failed or ran no
       live cell at all.

  Env file format (local/.env.ai is git-ignored through local/*; scripts/set-ai-live-keys.ps1 writes it):
      # one KEY=VALUE per line, no spaces around '='
      OPENAI_API_KEY=...
      ANTHROPIC_API_KEY="..."
      GEMINI_API_KEY=...
      GLM_API_KEY=...
  Create dedicated, low-limit keys for this purpose and revoke them afterwards. Never write a key anywhere else.

  Recording (-RecordSanitizedFixtures): sets KOAN_AI_RECORD_DIR to
  tests/Suites/AI/Connectors/<project>/Fixtures/Recorded/<provider>, so each live cell routes the adapter through the
  shared loopback wire server's recording proxy, which writes a sanitized JSON fixture per exchange (credential,
  organization, project, and cookie headers removed; IP addresses and key-shaped tokens replaced). Afterwards this
  script scans every written fixture for key-shaped strings, Authorization-style headers, and the literal key values
  it loaded, and fails loudly (exit 2) if it finds any.

  Concurrency: every project builds into one shared output path, so run this script alone; never run it beside another
  build or test. It runs one 'dotnet test' at a time and always passes -p:NuGetAudit=false.
.PARAMETER Provider
  Subset of providers to run: openai, anthropic, gemini, glm. Default: every provider whose key is present.
.PARAMETER RecordSanitizedFixtures
  Route live cells through the recording proxy and write sanitized fixtures (see above), then scan them.
.PARAMETER NoBuild
  Pass --no-build to dotnet test (build the test projects first, with the same -Configuration).
.PARAMETER EnvFile
  Env file path, relative to the repository root or absolute inside it. Default: local/.env.ai.
.PARAMETER Configuration
  Optional build configuration passed as -c (for example Release, to match a prior ratchet build). Default: dotnet's.
.EXAMPLE
  pwsh scripts/verify-ai-live.ps1
.EXAMPLE
  pwsh scripts/verify-ai-live.ps1 -Provider glm,anthropic -NoBuild
.EXAMPLE
  pwsh scripts/verify-ai-live.ps1 -RecordSanitizedFixtures
#>
[CmdletBinding()]
param(
  [ValidateSet('openai', 'anthropic', 'gemini', 'glm')]
  [string[]]$Provider = @(),
  [switch]$RecordSanitizedFixtures,
  [switch]$NoBuild,
  [string]$EnvFile = 'local/.env.ai',
  [string]$Configuration = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$connectorTests = Join-Path $repoRoot 'tests/Suites/AI/Connectors'
$artifactsDir = Join-Path $repoRoot 'artifacts/ai-live'
$receiptPrefix = 'KOAN_AI_LIVE_RECEIPT '

# Provider -> key variables (first present wins), test project, and test-name filter inside that project.
$catalog = @(
  [pscustomobject]@{ Id = 'openai';    Name = 'OpenAI';    KeyVariables = @('OPENAI_API_KEY');                 Project = 'Koan.AI.Connector.OpenAI.Tests';    NameFilter = 'OpenAi_live' },
  [pscustomobject]@{ Id = 'anthropic'; Name = 'Anthropic'; KeyVariables = @('ANTHROPIC_API_KEY');              Project = 'Koan.AI.Connector.Anthropic.Tests'; NameFilter = '' },
  [pscustomobject]@{ Id = 'gemini';    Name = 'Gemini';    KeyVariables = @('GEMINI_API_KEY', 'GOOGLE_API_KEY'); Project = 'Koan.AI.Connector.Gemini.Tests';    NameFilter = '' },
  [pscustomobject]@{ Id = 'glm';       Name = 'GLM';       KeyVariables = @('GLM_API_KEY', 'ZHIPU_API_KEY');   Project = 'Koan.AI.Connector.OpenAI.Tests';    NameFilter = 'Glm_live' }
)

function Write-Log {
  param([string]$Message)
  Write-Host "[verify-ai-live] $Message"
}

function Get-EnvValue {
  param([string]$Name)
  $value = [Environment]::GetEnvironmentVariable($Name, 'Process')
  if ([string]::IsNullOrWhiteSpace($value)) { return $null }
  return $value.Trim()
}

function Import-EnvFile {
  # Returns how many variables were set from the file. Values are never written to any stream.
  param([string]$Path)
  $loaded = 0
  foreach ($raw in [System.IO.File]::ReadAllLines($Path)) {
    $line = $raw.Trim()
    if ($line.Length -eq 0 -or $line.StartsWith('#')) { continue }
    if ($line.StartsWith('export ')) { $line = $line.Substring(7).TrimStart() }
    $eq = $line.IndexOf('=')
    if ($eq -lt 1) { continue }
    $name = $line.Substring(0, $eq).Trim()
    if ($name -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') { continue }
    $value = $line.Substring($eq + 1).Trim()
    if ($value.Length -ge 2 -and (($value.StartsWith('"') -and $value.EndsWith('"')) -or ($value.StartsWith("'") -and $value.EndsWith("'")))) {
      $value = $value.Substring(1, $value.Length - 2)
    }
    if ($value.Length -eq 0) { continue }
    if ($null -ne (Get-EnvValue -Name $name)) { continue }
    [Environment]::SetEnvironmentVariable($name, $value, 'Process')
    $loaded++
  }
  return $loaded
}

function Find-Key {
  # The first non-blank key among the provider's variables, or $null. The caller must never print it.
  param($Entry)
  foreach ($variable in $Entry.KeyVariables) {
    $value = Get-EnvValue -Name $variable
    if ($null -ne $value) { return $value }
  }
  return $null
}

function Hide-Secret {
  param([string]$Text, [string[]]$Secrets)
  foreach ($secret in $Secrets) {
    if (-not [string]::IsNullOrEmpty($secret)) { $Text = $Text.Replace($secret, '[redacted]') }
  }
  return $Text
}

function Get-Receipt {
  # Extracts receipt objects from log or trx text; trx escapes quotes, so decode before matching.
  param([string]$Text)
  $found = [System.Collections.Generic.List[object]]::new()
  $decoded = [System.Net.WebUtility]::HtmlDecode($Text)
  foreach ($match in [regex]::Matches($decoded, [regex]::Escape($receiptPrefix) + '(\{[^\r\n]*\})')) {
    try { $found.Add(($match.Groups[1].Value | ConvertFrom-Json)) } catch { Write-Log 'Ignored an unparseable receipt line.' }
  }
  return $found
}

function Get-Field {
  param($Receipt, [string]$Name)
  $property = $Receipt.PSObject.Properties[$Name]
  if ($null -eq $property -or $null -eq $property.Value) { return '-' }
  return [string]$property.Value
}

function Test-FixtureLeak {
  # Scans recorded fixtures for key-shaped strings, credential header names, and the literal key values.
  param([string]$Directory, [string[]]$Secrets)
  $problems = [System.Collections.Generic.List[string]]::new()
  if (-not (Test-Path -LiteralPath $Directory)) { return $problems }
  $patterns = [ordered]@{
    'sk- style key'         = '(?<![A-Za-z0-9])sk-[A-Za-z0-9_\-\*\.]{6,}'
    'AIza style key'        = 'AIza[0-9A-Za-z_\-]{20,}'
    'Zhipu style key'       = '\b[0-9a-fA-F]{32}\.[A-Za-z0-9]{8,}\b'
    'Bearer token'          = 'Bearer\s+[A-Za-z0-9._~+/=\-]+'
    'credential header'     = '"(?:authorization|proxy-authorization|x-api-key|x-goog-api-key|api-key|openai-organization|openai-project|anthropic-organization-id|cookie|set-cookie)"\s*:'
    'credential query'      = '[?&](?:key|api_key|apikey|access_token)=(?!\[redacted\])[^&\s"]+'
  }
  foreach ($file in Get-ChildItem -LiteralPath $Directory -Recurse -File -Filter '*.json') {
    $content = Get-Content -LiteralPath $file.FullName -Raw
    foreach ($label in $patterns.Keys) {
      if ([regex]::IsMatch($content, $patterns[$label], 'IgnoreCase')) {
        $problems.Add("$($file.Name): $label")
      }
    }
    foreach ($secret in $Secrets) {
      if (-not [string]::IsNullOrEmpty($secret) -and $content.Contains($secret)) {
        $problems.Add("$($file.Name): a loaded API key value")
      }
    }
  }
  return $problems
}

Push-Location $repoRoot
try {
  # 1. Env file: must be git-ignored, then loaded without overwriting the process environment.
  $envPath = if ([System.IO.Path]::IsPathRooted($EnvFile)) { $EnvFile } else { Join-Path $repoRoot $EnvFile }
  if (Test-Path -LiteralPath $envPath -PathType Leaf) {
    $relative = [System.IO.Path]::GetRelativePath($repoRoot, $envPath)
    if ($relative.StartsWith('..') -or [System.IO.Path]::IsPathRooted($relative)) {
      throw "[verify-ai-live] '$EnvFile' is outside the repository; keep the env file under local/."
    }
    & git check-ignore -q -- $relative
    if ($LASTEXITCODE -ne 0) {
      throw "[verify-ai-live] '$relative' is not ignored by git. Refusing to read keys from a file that could be committed."
    }
    $count = Import-EnvFile -Path $envPath
    Write-Log "Loaded $count variable(s) from $relative (existing process variables were kept; values are never printed)."
  }
  else {
    Write-Log "No env file at '$EnvFile'; using the process environment only."
  }

  # 2. Which providers are ready.
  $wanted = if ($Provider.Count -gt 0) { @($Provider | ForEach-Object { $_.ToLowerInvariant() }) } else { @($catalog | ForEach-Object { $_.Id }) }
  $ready = [System.Collections.Generic.List[object]]::new()
  $status = foreach ($entry in $catalog) {
    $state = 'skipped'
    $reason = ($entry.KeyVariables -join ' or ') + ' not set'
    if ($wanted -notcontains $entry.Id) {
      $reason = 'not selected (-Provider)'
    }
    elseif ($null -ne (Find-Key -Entry $entry)) {
      $state = 'ready'
      $reason = 'key present'
      $ready.Add($entry)
    }
    [pscustomobject]@{ Provider = $entry.Id; State = $state; Detail = $reason }
  }
  Write-Host (($status | Format-Table -AutoSize | Out-String).TrimEnd())

  if ($ready.Count -eq 0) {
    Write-Log 'Every provider was skipped: no API key is available. Nothing was run and nothing failed.'
    Write-Log "Supply keys with 'pwsh scripts/set-ai-live-keys.ps1' (writes the git-ignored local/.env.ai) or set OPENAI_API_KEY, ANTHROPIC_API_KEY, GEMINI_API_KEY (or GOOGLE_API_KEY), GLM_API_KEY (or ZHIPU_API_KEY) in the process environment."
    exit 0
  }

  New-Item -ItemType Directory -Force -Path $artifactsDir | Out-Null
  $secrets = @($catalog | ForEach-Object { Find-Key -Entry $_ } | Where-Object { $null -ne $_ } | Select-Object -Unique)

  $previousLive = Get-EnvValue -Name 'KOAN_AI_LIVE'
  $previousRecord = Get-EnvValue -Name 'KOAN_AI_RECORD_DIR'
  $rows = [System.Collections.Generic.List[object]]::new()
  $failed = [System.Collections.Generic.List[string]]::new()
  $blockedProviders = [System.Collections.Generic.List[string]]::new()
  $leaks = [System.Collections.Generic.List[string]]::new()

  try {
    [Environment]::SetEnvironmentVariable('KOAN_AI_LIVE', '1', 'Process')

    # 3. One provider at a time: the projects share one output path.
    foreach ($entry in $ready) {
      $csproj = Join-Path $connectorTests "$($entry.Project)/$($entry.Project).csproj"
      if (-not (Test-Path -LiteralPath $csproj)) { throw "[verify-ai-live] Test project not found: $csproj" }

      $recordDir = $null
      if ($RecordSanitizedFixtures) {
        $recordDir = Join-Path $connectorTests "$($entry.Project)/Fixtures/Recorded/$($entry.Id)"
        New-Item -ItemType Directory -Force -Path $recordDir | Out-Null
        [Environment]::SetEnvironmentVariable('KOAN_AI_RECORD_DIR', $recordDir, 'Process')
      }
      else {
        [Environment]::SetEnvironmentVariable('KOAN_AI_RECORD_DIR', $null, 'Process')
      }

      $filter = 'Category=LiveAi'
      if ($entry.NameFilter) { $filter += "&FullyQualifiedName~$($entry.NameFilter)" }

      $log = Join-Path $artifactsDir "$($entry.Id).log"
      $trxName = "$($entry.Id).trx"
      $trx = Join-Path $artifactsDir $trxName
      Remove-Item -LiteralPath $trx -ErrorAction SilentlyContinue

      $arguments = @('test', $csproj, '-p:NuGetAudit=false', '--nologo', '--filter', $filter,
        '--logger', 'console;verbosity=detailed', '--logger', "trx;LogFileName=$trxName", '--results-directory', $artifactsDir)
      if ($Configuration) { $arguments += @('-c', $Configuration) }
      if ($NoBuild) { $arguments += '--no-build' }

      Write-Log "Running live cells for $($entry.Name): $($entry.Project) (log: artifacts/ai-live/$($entry.Id).log)"
      $output = & dotnet @arguments 2>&1 | ForEach-Object { $_.ToString() }
      $exitCode = $LASTEXITCODE
      $text = Hide-Secret -Text ($output -join [Environment]::NewLine) -Secrets $secrets
      [System.IO.File]::WriteAllText($log, $text)

      $receipts = @(Get-Receipt -Text $text)
      if ($receipts.Count -eq 0 -and (Test-Path -LiteralPath $trx)) {
        $receipts = @(Get-Receipt -Text (Hide-Secret -Text (Get-Content -LiteralPath $trx -Raw) -Secrets $secrets))
      }
      $receipts = @($receipts | Group-Object { "$($_.provider)/$($_.operation)" } | ForEach-Object { $_.Group[0] })

      # A cell that met an account-side refusal (no credit, a model the account does not offer) prints a receipt
      # with a 'blocked' reason and skips: that is neither a pass nor a Koan failure, and the table says so.
      $blocked = @($receipts | Where-Object { $null -ne $_.PSObject.Properties['blocked'] })
      $outcome = if ($exitCode -eq 0) { 'pass' } else { 'FAIL' }
      if ($exitCode -eq 0 -and $receipts.Count -eq 0) {
        $outcome = 'FAIL (no live cell ran)'
      }
      if ($outcome -ne 'pass') {
        $failed.Add($entry.Id)
        Write-Log "$($entry.Name) failed (exit $exitCode). Last output lines:"
        $text -split "`r?`n" | Select-Object -Last 25 | ForEach-Object { Write-Host "  $_" }
      }

      foreach ($receipt in $receipts) {
        $rows.Add([pscustomobject]@{
            provider  = $entry.Id
            operation = Get-Field -Receipt $receipt -Name 'operation'
            model     = Get-Field -Receipt $receipt -Name 'model'
            latencyMs = Get-Field -Receipt $receipt -Name 'latencyMs'
            tokensIn  = Get-Field -Receipt $receipt -Name 'tokensIn'
            tokensOut = Get-Field -Receipt $receipt -Name 'tokensOut'
            result    = if ($null -ne $receipt.PSObject.Properties['blocked']) { [string]$receipt.blocked } else { $outcome }
          })
      }
      if ($blocked.Count -gt 0) { $blockedProviders.Add($entry.Id) }
      if ($receipts.Count -eq 0) {
        $rows.Add([pscustomobject]@{ provider = $entry.Id; operation = '-'; model = '-'; latencyMs = '-'; tokensIn = '-'; tokensOut = '-'; result = $outcome })
      }

      # The log is scrubbed above; a leak into it would already have been replaced, so report that it happened.
      if ($secrets | Where-Object { -not [string]::IsNullOrEmpty($_) -and ($output -join "`n").Contains($_) }) {
        $leaks.Add("artifacts/ai-live/$($entry.Id).log: test output contained a loaded API key value (scrubbed from the log)")
      }

      if ($RecordSanitizedFixtures) {
        foreach ($problem in (Test-FixtureLeak -Directory $recordDir -Secrets $secrets)) {
          $leaks.Add("Fixtures/Recorded/$($entry.Id)/$problem")
        }
      }
    }
  }
  finally {
    [Environment]::SetEnvironmentVariable('KOAN_AI_LIVE', $previousLive, 'Process')
    [Environment]::SetEnvironmentVariable('KOAN_AI_RECORD_DIR', $previousRecord, 'Process')
  }

  Write-Host ''
  Write-Host (($rows | Format-Table -AutoSize | Out-String).TrimEnd())
  Write-Host ''

  if ($leaks.Count -gt 0) {
    Write-Host '[verify-ai-live] SECRET LEAK DETECTED. Delete the affected files, rotate the key, and do not commit.' -ForegroundColor Red
    foreach ($leak in $leaks) { Write-Host "  $leak" -ForegroundColor Red }
    exit 2
  }

  if ($RecordSanitizedFixtures) {
    Write-Log 'Recorded fixtures scanned: no key-shaped string and no credential header found.'
  }

  if ($failed.Count -gt 0) {
    Write-Log "FAILED: $($failed -join ', ')"
    exit 1
  }

  if ($blockedProviders.Count -gt 0) {
    Write-Log "OK, with cells blocked by the provider account (not verified, not a Koan failure): $(($blockedProviders | Select-Object -Unique) -join ', ')"
  }
  else {
    Write-Log 'OK'
  }
}
finally {
  Pop-Location
}
