<#
.SYNOPSIS
  Stores provider API keys for scripts/verify-ai-live.ps1 in the git-ignored local/.env.ai.
.DESCRIPTION
  Prompts for each provider key with masked input and writes KEY=VALUE lines to local/.env.ai.
  Nothing is echoed, logged, or placed in the process environment, and no key is ever passed on a
  command line. Press Enter at a prompt to leave that provider as it is.

  Run it yourself in an interactive terminal. It refuses to run when the target file is not ignored
  by git, and it never prints a key or its length.

  Create a dedicated, low-limit key for this purpose at each provider and revoke it when you are done:
    OpenAI     https://platform.openai.com/api-keys
    Anthropic  https://platform.claude.com/settings/keys
    Gemini     https://aistudio.google.com/api-keys
    GLM        https://open.bigmodel.cn/usercenter/proj-mgmt/apikeys   (international: https://z.ai/manage-apikey/apikey-list)
.PARAMETER EnvFile
  Target file, relative to the repository root. Default: local/.env.ai.
.PARAMETER Status
  Only report which providers have a key stored; prompt for nothing.
.EXAMPLE
  pwsh scripts/set-ai-live-keys.ps1
.EXAMPLE
  pwsh scripts/set-ai-live-keys.ps1 -Status
#>
[CmdletBinding()]
param(
    [string]$EnvFile = 'local/.env.ai',
    [switch]$Status
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$target = Join-Path $repoRoot $EnvFile

$providers = @(
    @{ Name = 'OpenAI';    Variable = 'OPENAI_API_KEY' },
    @{ Name = 'Anthropic'; Variable = 'ANTHROPIC_API_KEY' },
    @{ Name = 'Gemini';    Variable = 'GEMINI_API_KEY' },
    @{ Name = 'GLM';       Variable = 'GLM_API_KEY' }
)

Push-Location $repoRoot
try {
    & git check-ignore -q -- $EnvFile
    if ($LASTEXITCODE -ne 0) {
        throw "[set-ai-live-keys] '$EnvFile' is not ignored by git. Refusing to write a key where it could be committed."
    }
}
finally {
    Pop-Location
}

# Existing file content is preserved line by line; only the variables entered below are replaced.
$lines = [System.Collections.Generic.List[string]]::new()
$stored = @{}
if (Test-Path -LiteralPath $target) {
    foreach ($line in [System.IO.File]::ReadAllLines($target)) {
        $lines.Add($line)
        if ($line -match '^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*\S') { $stored[$Matches[1]] = $true }
    }
}

if ($Status) {
    foreach ($provider in $providers) {
        $state = if ($stored.ContainsKey($provider.Variable)) { 'stored' } else { 'not set' }
        Write-Host ("[set-ai-live-keys] {0,-10} {1}" -f $provider.Name, $state)
    }
    return
}

if ([Console]::IsInputRedirected) {
    throw '[set-ai-live-keys] This script needs an interactive terminal: keys are read with masked input, never from a pipe or an argument.'
}

$changed = $false
foreach ($provider in $providers) {
    $state = if ($stored.ContainsKey($provider.Variable)) { 'stored; Enter keeps it' } else { 'not set; Enter skips' }
    $secure = Read-Host -AsSecureString -Prompt ("{0} key ({1})" -f $provider.Name, $state)
    if ($secure.Length -eq 0) { continue }

    $value = [System.Net.NetworkCredential]::new('', $secure).Password.Trim()
    if ($value -match '[\r\n\s"'']') {
        Write-Host ("[set-ai-live-keys] {0}: the value contains whitespace or quotes and was not stored." -f $provider.Name)
        continue
    }

    $entry = "$($provider.Variable)=$value"
    $index = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match ("^\s*{0}\s*=" -f [regex]::Escape($provider.Variable))) { $index = $i; break }
    }
    if ($index -ge 0) { $lines[$index] = $entry } else { $lines.Add($entry) }
    $changed = $true
    Write-Host ("[set-ai-live-keys] {0}: stored." -f $provider.Name)
}

if (-not $changed) {
    Write-Host '[set-ai-live-keys] Nothing entered; the file was left as it was.'
    return
}

$directory = Split-Path -Parent $target
if (-not (Test-Path -LiteralPath $directory)) { New-Item -ItemType Directory -Path $directory | Out-Null }
[System.IO.File]::WriteAllLines($target, $lines, [System.Text.UTF8Encoding]::new($false))

if (-not $IsWindows) { & chmod 600 -- $target }

Write-Host "[set-ai-live-keys] Wrote $EnvFile. Verify with: pwsh scripts/verify-ai-live.ps1"
