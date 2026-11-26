[CmdletBinding()]
param(
    [string[]]$Roots = @("docs"),
    [string]$TermMapPath = "docs/_term-map.json",
    [string]$RedirectStubRoot = "documentation",
    [string[]]$Exclude = @('docs/archive/**', 'docs/migration/**', 'docs/proposals/**', 'docs/external/**', 'docs/templates/**', 'docs/reference/_generated/**'),
    [switch]$EnforceFrontMatter,
    [switch]$FailOnWarning,
    [ValidateSet('table','list','json')]
    [string]$Output = 'table',
    [switch]$ValidateToc
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Get-Location).ProviderPath
$modulePath = Join-Path $PSScriptRoot "KoanDocs.Tools.psm1"
Import-Module $modulePath -Force

$hasYaml = $false
try {
    if (Get-Command ConvertFrom-Yaml -ErrorAction SilentlyContinue) { $hasYaml = $true }
    else { Import-Module powershell-yaml -ErrorAction Stop | Out-Null; $hasYaml = $true }
}
catch { }


$termMap = @{}
$termMapFile = Join-Path $repoRoot $TermMapPath
if (Test-Path $termMapFile) {
    try {
        $tm = Get-Content -Path $termMapFile -Raw | ConvertFrom-Json
        # Normalize to hashtable for StrictMode safety
        if ($null -ne $tm) {
            if ($tm -is [System.Collections.IDictionary]) {
                $termMap = $tm
            }
            else {
                $h = @{}
                foreach ($p in $tm.PSObject.Properties) { $h[$p.Name] = $p.Value }
                $termMap = $h
            }
        }
    }
    catch {
        Write-Warning "Unable to parse term map at ${TermMapPath}: $_"
        $termMap = @{}
    }
}

function Resolve-DocData {
    param(
        [string]$RelativePath,
        [hashtable]$Cache
    )

    if ($Cache.ContainsKey($RelativePath)) {
        return $Cache[$RelativePath]
    }

    $fullPath = Join-Path $repoRoot $RelativePath
    if (-not (Test-Path $fullPath)) {
        return $null
    }

    $content = Get-Content -Path $fullPath -Raw
    if ($null -eq $content) { $content = "" }

    $isEmpty = [string]::IsNullOrEmpty($content)
    if ($isEmpty) {
        $frontMatter = @{}
        $headings = @()
        $links = @()
        $anchorSlugs = @{}
    }
    else {
        $frontMatter = Get-KoanDocFrontMatter -Content $content
        $headings = Get-KoanDocHeadings -Content $content
        $links = Get-KoanDocLinks -Content $content -FilePath $fullPath -RepositoryRoot $repoRoot
        $anchorSlugs = @{}
        foreach ($heading in $headings) {
            $slug = Get-KoanAnchorSlug -HeadingText $heading.Text
            if (-not $anchorSlugs.ContainsKey($slug)) {
                $anchorSlugs[$slug] = 0
            }
            $anchorSlugs[$slug]++
        }
    }

    $data = [PSCustomObject]@{
        Path        = $RelativePath
        Content     = $content
        FrontMatter = $frontMatter
        Headings    = $headings
        Links       = $links
        AnchorSlugs = $anchorSlugs
        IsEmpty     = $isEmpty
    }

    $Cache[$RelativePath] = $data
    return $data
}

$files = @()
foreach ($root in $Roots) {
    $absoluteRoot = Join-Path $repoRoot $root
    if (-not (Test-Path $absoluteRoot)) { continue }
    $files += Get-ChildItem -Path $absoluteRoot -Recurse -Filter *.md | Where-Object { -not $_.PSIsContainer }
}

$files = $files | Sort-Object FullName -Unique

$documentCache = @{}
foreach ($file in $files) {
    $relativePath = Get-KoanRelativePath -FullPath $file.FullName -RepositoryRoot $repoRoot
    if ($null -eq $relativePath) { continue }

    # Apply exclude patterns (wildcards)
    $skip = $false
    foreach ($pattern in $Exclude) {
        if ($relativePath -like $pattern) { $skip = $true; break }
    }
    if ($skip) { continue }

    $documentCache[$relativePath] = Resolve-DocData -RelativePath $relativePath -Cache $documentCache
}

$issues = New-Object System.Collections.Generic.List[object]

$allowedTypes = @("REF", "GUIDE", "ARCH", "DEV", "SUPPORT", "ARCHITECTURE", "REFERENCE", "ENGINEERING", "DESIGN", "SPEC", "RECIPE", "RFC", "PLAN", "ANALYSIS")
$allowedDomains = @("core", "data", "web", "ai", "flow", "messaging", "storage", "media", "orchestration", "scheduling", "jobs", "mcp", "observability", "identity", "framework", "architecture", "engineering", "performance", "troubleshooting", "platform", "canon", "operations", "cache", "tenancy", "communication", "testing", "security")
$allowedStatuses = @("current", "draft", "deprecated", "archived", "superseded", "proposed", "open-for-review", "active", "resolved")
$allowedAudience = @("developers", "architects", "ai-agents", "maintainers", "contributors", "release-engineers", "support-engineers", "security-engineers", "technical-leads", "ai-engineers", "operators", "module-authors", "framework-authors", "implementers", "external-architects", "frontier-models")

function Add-Issue {
    param(
        [string]$Path,
        [string]$Severity,
        [string]$Check,
        [string]$Message
    )

    $issues.Add([PSCustomObject]@{
            Path     = $Path
            Severity = $Severity
            Check    = $Check
            Message  = $Message
        }) | Out-Null
}

function Get-TocEntries {
    param([string]$TocFile)

    $entries = New-Object System.Collections.Generic.List[object]
    if (-not (Test-Path $TocFile)) { return $entries }

    if (-not $hasYaml) {
        Add-Issue -Path 'docs/toc.yml' -Severity 'Warning' -Check 'TOC' -Message 'YAML module not available; skipping TOC href validation'
        return $entries
    }

    try {
        $toc = Get-Content -Path $TocFile -Raw | ConvertFrom-Yaml
        if ($null -eq $toc) { return $entries }

        function Walk($node) {
            if ($null -eq $node) { return }
            if ($node -is [System.Collections.IEnumerable] -and -not ($node -is [string])) {
                foreach ($n in $node) { Walk $n }
                return
            }
            $ps = $node.PSObject
            if ($ps -and $ps.Properties["href"]) {
                $href = $ps.Properties["href"].Value
                if ($href) { $entries.Add([pscustomobject]@{ href = $href }) | Out-Null }
            }
            if ($ps -and $ps.Properties["items"]) { Walk $ps.Properties["items"].Value }
        }

        Walk $toc
        return $entries
    }
    catch {
        Add-Issue -Path 'docs/toc.yml' -Severity 'Error' -Check 'TOC' -Message "Failed to parse YAML: $($_.Exception.Message)"
        return $entries
    }

    return $entries
}

function Get-AudienceValues {
    param($Value)

    if ($null -eq $Value) { return @() }

    if ($Value -is [string]) {
        return @($Value)
    }

    if ($Value -is [System.Collections.IEnumerable]) {
        $items = @()
        foreach ($entry in $Value) {
            $items += $entry
        }
        return $items
    }

    return @($Value.ToString())
}

$docEntries = @($documentCache.Values)
foreach ($entry in $docEntries) {
    $relativePath = $entry.Path

    if ($relativePath -like 'docs/api/*') {
        continue
    }

    if ($entry.IsEmpty) {
        Add-Issue -Path $relativePath -Severity "Error" -Check "Content" -Message "Document has no content"
        continue
    }

    $frontMatter = $entry.FrontMatter
    if ((-not ($frontMatter -is [System.Collections.IDictionary])) -or ($frontMatter.Count -eq 0)) {
        $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
        Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "Missing front-matter block"
        continue
    }

    foreach ($required in @("type", "domain", "audience", "status", "last_updated", "framework_version", "validation")) {
        if (-not $frontMatter.Contains($required)) {
            $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
            Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "Missing required key '$required'"
        }
    }

    if ($frontMatter.Contains("type")) {
        $typeValue = $frontMatter["type"]
        if ($allowedTypes -notcontains $typeValue) {
            $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
            Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "type '$typeValue' should be one of: $($allowedTypes -join ', ')"
        }
    }

    if ($frontMatter.Contains("domain")) {
        $domainValue = $frontMatter["domain"]
        if ($allowedDomains -notcontains $domainValue) {
            $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
            Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "domain '$domainValue' should be one of: $($allowedDomains -join ', ')"
        }
    }

    if ($frontMatter.Contains("status")) {
        $statusValue = $frontMatter["status"]
        if ($allowedStatuses -notcontains $statusValue) {
            $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
            Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "status '$statusValue' should be one of: $($allowedStatuses -join ', ')"
        }
    }

    if ($frontMatter.Contains("audience")) {
        $audienceValues = Get-AudienceValues -Value $frontMatter["audience"]
        if ((@($audienceValues)).Count -eq 0) {
            $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
            Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "audience must list at least one value"
        }
        foreach ($aud in $audienceValues) {
            if ($allowedAudience -notcontains $aud) {
                Add-Issue -Path $relativePath -Severity "Warning" -Check "FrontMatter" -Message "audience value '$aud' is not in the preferred set ($($allowedAudience -join ', '))"
            }
        }
    }

    if ($frontMatter.Contains("last_updated")) {
        $lastUpdated = $frontMatter["last_updated"]
        if (-not [datetime]::TryParseExact($lastUpdated, "yyyy-MM-dd", $null, [System.Globalization.DateTimeStyles]::None, [ref]([datetime]::MinValue))) {
            $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
            Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "last_updated '$lastUpdated' must use YYYY-MM-DD"
        }
    }

    if ($frontMatter.Contains("framework_version")) {
        $frameworkVersionValue = $frontMatter["framework_version"]
        # Normalize stray quotes from certain front-matter serializers
        if ($frameworkVersionValue -is [string]) { $frameworkVersionValue = $frameworkVersionValue.Trim('"', "'") }
        if ($frameworkVersionValue -notmatch '^v\d+\.\d+\.\d+(\+)?$') {
            $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
            Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "framework_version '$frameworkVersionValue' should follow semantic versioning (v0.x.y[+])"
        }
    }

    if ($frontMatter.Contains("validation")) {
        $validation = $frontMatter["validation"]
        if ($validation -is [string]) {
            # Accept legacy single date string
            if (-not [datetime]::TryParseExact($validation, "yyyy-MM-dd", $null, [System.Globalization.DateTimeStyles]::None, [ref]([datetime]::MinValue))) {
                $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
                Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "validation '$validation' should use YYYY-MM-DD"
            }
        }
        elseif ($validation -is [System.Collections.IDictionary]) {
            if ($validation.Contains("date_last_tested")) {
                $validationDate = $validation["date_last_tested"]
                if ($validationDate -and -not [datetime]::TryParseExact($validationDate, "yyyy-MM-dd", $null, [System.Globalization.DateTimeStyles]::None, [ref]([datetime]::MinValue))) {
                    $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
                    Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "validation.date_last_tested '$validationDate' must use YYYY-MM-DD"
                }
            }
        }
        else {
            $sev = if ($EnforceFrontMatter) { "Error" } else { "Warning" }
            Add-Issue -Path $relativePath -Severity $sev -Check "FrontMatter" -Message "validation block should be a date string or mapping"
        }
    }

    # Records that describe the tree as it was -- decisions, initiatives, assessments, archives --
    # keep historical source/test/sample pointers intact rather than rewriting dated records.
    $isHistoricalRecord = ($relativePath -match '^docs/(decisions|initiatives|assessment|epic-assessment|archive|proposals|migration)/') -or
        ($relativePath -match '(-ledger|-implementation-plan)\.md$') -or
        ([System.IO.Path]::GetFileName($relativePath) -like '_*')

    # Link checks
    foreach ($link in $entry.Links) {
        if ($link.IsExternal) { continue }

        if ($null -eq $link.Path) {
            if (-not [string]::IsNullOrEmpty($link.Raw) -and $link.Raw -match '^#' -and $link.Raw.Length -gt 1) {
                $slug = $link.Raw.TrimStart('#')
                if (-not $entry.AnchorSlugs.ContainsKey($slug)) {
                    Add-Issue -Path $relativePath -Severity "Error" -Check "Links" -Message "Anchor '#$slug' not found in document"
                }
            }
            continue
        }

        if ($link.Path -match '(^|/)documentation/') {
            Add-Issue -Path $relativePath -Severity "Error" -Check "Redirects" -Message "Link references legacy /documentation path '$($link.Raw)'"
            continue
        }

        $targetFullPath = Join-Path $repoRoot $link.Path
        if (-not (Test-Path $targetFullPath)) {
            if ($isHistoricalRecord -and $link.Path -notmatch '^docs/') {
                continue
            }
            Add-Issue -Path $relativePath -Severity "Error" -Check "Links" -Message "Target '$($link.Raw)' does not exist"
            continue
        }

        # Only validate anchors into markdown targets. A path like `Foo.cs#L271` is a GitHub
        # source line-number anchor (or another tool's fragment), not a markdown heading slug,
        # so heading-slug validation does not apply.
        if ((-not [string]::IsNullOrEmpty($link.Anchor)) -and ($link.Path -match '\.(md|markdown)$')) {
            $targetData = Resolve-DocData -RelativePath $link.Path -Cache $documentCache
            if ($null -eq $targetData) {
                continue
            }

            $anchorSlug = Get-KoanAnchorSlug -HeadingText $link.Anchor
            if (-not $targetData.AnchorSlugs.ContainsKey($anchorSlug)) {
                Add-Issue -Path $relativePath -Severity "Error" -Check "Links" -Message "Anchor '#$($link.Anchor)' missing in '$($link.Path)'"
            }
        }
    }

    # Repository paths cited in backticks rather than as markdown links. The Links check above
    # only sees [text](target); a path written as `docs/guides/x.md` is invisible to it, which is
    # how three dead references survived every sweep.
    if (-not $isHistoricalRecord) {
        $citedPaths = [regex]::Matches(
            $entry.Content,
            '`((?:docs|src|samples|tests|scripts|templates|packaging|tools)/[A-Za-z0-9_./-]+\.[A-Za-z0-9]+)`')
        foreach ($match in $citedPaths) {
            $cited = $match.Groups[1].Value
            # A glob or placeholder segment is illustrative, not a citation.
            if ($cited -match '[*{]') { continue }
            if (Test-Path (Join-Path $repoRoot $cited)) { continue }
            Add-Issue -Path $relativePath -Severity "Error" -Check "Paths" -Message "Cited path '$cited' does not exist"
        }
    }

    # Term map enforcement
    if ((@($termMap.Keys)).Count -gt 0) {
        foreach ($preferred in $termMap.Keys) {
            $discouraged = $termMap[$preferred]
            if ($null -eq $discouraged) { continue }
            foreach ($term in @($discouraged)) {
                if ([string]::IsNullOrWhiteSpace($term)) { continue }
                if ($entry.Content -match "(?i)\b$([regex]::Escape($term))\b") {
                    Add-Issue -Path $relativePath -Severity "Warning" -Check "Terminology" -Message "Use '$preferred' instead of '$term'"
                }
            }
        }
    }

    if ($entry.Content -match '(?i)/documentation/') {
        Add-Issue -Path $relativePath -Severity "Warning" -Check "Redirects" -Message "Document references '/documentation/' in raw text"
    }
}

    # Optional TOC validation gate
    if ($ValidateToc) {
        $tocPath = Join-Path $repoRoot 'docs/toc.yml'
        if (-not (Test-Path $tocPath)) {
            Add-Issue -Path 'docs/toc.yml' -Severity 'Error' -Check 'TOC' -Message 'TOC not found at docs/toc.yml'
        }
        else {
            $tocEntries = Get-TocEntries -TocFile $tocPath
            foreach ($e in $tocEntries) {
                $href = [string]$e.href
                if ([string]::IsNullOrWhiteSpace($href)) { continue }
                if ($href -match '^[a-z]+://') { continue } # external link
                $hrefNoAnchor = $href.Split('#')[0]
                if ([string]::IsNullOrWhiteSpace($hrefNoAnchor)) { continue }
                # Only validate markdown and YAML references
                if ($hrefNoAnchor -notmatch "\.(md|yml)$") { continue }
                $target = Join-Path (Join-Path $repoRoot 'docs') $hrefNoAnchor
                if (-not (Test-Path $target)) {
                    Add-Issue -Path 'docs/toc.yml' -Severity 'Error' -Check 'TOC' -Message "Missing target for href '$href'"
                }
            }
        }
    }

# --- ADR precedence -------------------------------------------------------------------------------
# A retired decision that does not say what replaced it is a trap: a reader — human or agent — finds
# coherent, confident guidance with no signal that it is dead. That happened: MESS-0026 (Retired) was
# cited as live policy in a shipped ADR. Every retired decision must therefore point forward, and every
# forward pointer must resolve.
$adrDir = Join-Path $repoRoot 'docs/decisions'
if (-not (Test-Path $adrDir)) {
    # Never skip silently: an absent decision directory means the check did not run, and a check that
    # quietly does nothing is worse than no check at all.
    Add-Issue -Path 'docs/decisions' -Severity 'Error' -Check 'AdrPrecedence' `
        -Message 'Decision directory not found; the ADR precedence check could not run.'
}
else {
    $adrFiles = Get-ChildItem -LiteralPath $adrDir -Filter '*.md' -File |
        Where-Object { $_.Name -notin @('index.md', 'README.md', '_template.md') }

    # The id comes from the filename: most decisions carry no 'id:' key, so frontmatter alone would leave
    # the checker blind to the majority of the corpus and let pointers to real ADRs read as broken.
    $knownIds = @{}
    $duplicateIds = @{}
    foreach ($adr in $adrFiles) {
        # A companion note (DX-0046-IMPLEMENTATION.md) documents the same decision; it is not a second one.
        if ($adr.Name -match '-(IMPLEMENTATION|NOTES|ADDENDUM)\.md$') { continue }
        if ($adr.Name -notmatch '^([A-Za-z]+-\d{4})-') { continue }
        $adrId = $Matches[1].ToUpperInvariant()
        if ($knownIds.ContainsKey($adrId)) {
            if (-not $duplicateIds.ContainsKey($adrId)) { $duplicateIds[$adrId] = @($knownIds[$adrId]) }
            $duplicateIds[$adrId] += $adr.Name
        }
        else { $knownIds[$adrId] = $adr.Name }
    }

    # One id, one decision. Reusing a taken number produces two documents a reader cannot tell apart, and
    # every cross-reference to that number becomes ambiguous.
    foreach ($dupe in $duplicateIds.Keys) {
        Add-Issue -Path "docs/decisions/$($duplicateIds[$dupe][-1])" -Severity 'Error' -Check 'AdrPrecedence' `
            -Message "ADR id '$dupe' is used by more than one decision: $($duplicateIds[$dupe] -join ', '). Allocate the next unused number."
    }

    foreach ($adr in $adrFiles) {
        $rel = "docs/decisions/$($adr.Name)"
        $text = Get-Content -Raw -LiteralPath $adr.FullName
        $status = if ($text -match '(?m)^status:\s*(.+?)\s*$') { $Matches[1].Trim().ToLowerInvariant() } else { '' }

        # One spelling only. 'superseded-by' drifted in alongside 'superseded_by'; a checker that accepts
        # both teaches neither.
        if ($text -match '(?m)^superseded-by:') {
            Add-Issue -Path $rel -Severity 'Error' -Check 'AdrPrecedence' `
                -Message "Uses 'superseded-by'; the key is 'superseded_by' (underscore, matching last_updated)."
        }

        $forward = if ($text -match '(?m)^superseded_by:\s*(.+?)\s*$') { $Matches[1].Trim() } else { $null }
        $amended = if ($text -match '(?m)^amended_by:\s*(.+?)\s*$') { $Matches[1].Trim() } else { $null }

        if ($status -in @('superseded', 'retired', 'deprecated', 'archived')) {
            if (-not $forward) {
                Add-Issue -Path $rel -Severity 'Error' -Check 'AdrPrecedence' `
                    -Message "status '$status' but no 'superseded_by'. Name the decision that replaced it, or 'none' when the capability was removed outright."
            }
            if ($text -notmatch '(?m)^>\s*\*\*') {
                Add-Issue -Path $rel -Severity 'Error' -Check 'AdrPrecedence' `
                    -Message "status '$status' but no leading '> **...**' banner. Front-matter is invisible to someone reading the body."
            }
        }

        # Backward and forward must agree. ARCH-0056 declared 'supersedes: ARCH-0053' while ARCH-0053 said
        # nothing — so a reader arriving at the retired decision had no way to reach the live one. A
        # one-directional link is the whole failure mode this check exists to prevent.
        # Older decisions write '**Supersedes:** X' in bold body text rather than a front-matter key.
        # A checker that only understood the front-matter form missed AI-0015 -> AI-0014 entirely.
        $selfId = if ($adr.Name -match '^([A-Za-z]+-\d{4})-') { $Matches[1].ToUpperInvariant() } else { $null }
        $supersedesRaw = if ($text -match '(?m)^\**supersedes:?\**[ \t]*\r?\n((?:[ \t]*-[ \t]*[A-Za-z]+-\d{4}[^\r\n]*\r?\n)+)') { $Matches[1] }
                         elseif ($text -match '(?m)^\**supersedes:?\**\s*(.+?)\s*$') { $Matches[1] }
                         else { '' }
        $listed = [regex]::Matches($supersedesRaw, '\b([A-Za-z]+-\d{4})\b') |
            ForEach-Object { $_.Groups[1].Value.ToUpperInvariant() } | Select-Object -Unique

        foreach ($older in $listed) {
            if ($older -eq $selfId) { continue }
            if (-not $knownIds.ContainsKey($older)) {
                Add-Issue -Path $rel -Severity 'Error' -Check 'AdrPrecedence' `
                    -Message "supersedes names '$older', which is not an ADR id in docs/decisions."
                continue
            }
            $olderText = Get-Content -Raw -LiteralPath (Join-Path $adrDir $knownIds[$older])
            # Either forward key satisfies this. A dead decision is 'superseded_by'; one that still stands
            # while a later decision replaces part of it is 'amended_by'. Both let a reader move forward,
            # which is the property being checked; which one is right is the author's judgement.
            $pointsForward = $olderText -match "(?mi)^(\**(superseded|amended)[_ ]by:?\**).*$([regex]::Escape($selfId))"
            if ($selfId -and -not $pointsForward) {
                Add-Issue -Path "docs/decisions/$($knownIds[$older])" -Severity 'Error' -Check 'AdrPrecedence' `
                    -Message "$selfId declares it supersedes this decision, but this decision does not point forward. Add 'superseded_by: $selfId' if it is fully replaced, or 'amended_by: $selfId' if it still stands in part."
            }
        }

        # Every pointer resolves, whichever direction it goes.
        foreach ($pair in @(@{ Key = 'superseded_by'; Value = $forward }, @{ Key = 'amended_by'; Value = $amended })) {
            if (-not $pair.Value) { continue }
            if ($pair.Value.Trim() -eq 'none') { continue }
            $ids = [regex]::Matches($pair.Value, '\b([A-Za-z]+-\d{4})\b') |
                ForEach-Object { $_.Groups[1].Value.ToUpperInvariant() } | Select-Object -Unique
            if (-not $ids) {
                Add-Issue -Path $rel -Severity 'Error' -Check 'AdrPrecedence' `
                    -Message "$($pair.Key) is '$($pair.Value)', which names no ADR id. Use an id, or 'none' when nothing replaced it."
            }
            foreach ($id in $ids) {
                if (-not $knownIds.ContainsKey($id)) {
                    Add-Issue -Path $rel -Severity 'Error' -Check 'AdrPrecedence' `
                        -Message "$($pair.Key) names '$id', which is not an ADR id in docs/decisions."
                }
            }
        }
    }
}

$errors = @($issues | Where-Object { $_.Severity -eq "Error" })
$warnings = @($issues | Where-Object { $_.Severity -eq "Warning" })

$issueCount = $issues.Count
$errorCount = $errors.Count
$warningCount = $warnings.Count

if ($issueCount -eq 0) {
    Write-Host "All documentation checks passed"
}
else {
    $sorted = $issues | Sort-Object Path, Severity
    switch ($Output) {
        'json' { $sorted | ConvertTo-Json -Depth 6 | Write-Output }
        'list' { $sorted | Format-List Path, Severity, Check, Message }
        default { $sorted | Format-Table -AutoSize }
    }
    if ($Output -ne 'json') {
        Write-Host "Errors: $errorCount; Warnings: $warningCount"
    }
}

if ($errorCount -gt 0) {
    exit 1
}

if ($FailOnWarning -and $warningCount -gt 0) {
    exit 1
}

exit 0
