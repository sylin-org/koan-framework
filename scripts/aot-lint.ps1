<#
.SYNOPSIS
  Reject the constructs ILC cannot compile, in the pull request that introduces them.

.DESCRIPTION
  `scripts/aot-verify.ps1` publishes and runs the real binary, and it is the authority -- but it costs
  minutes. That leaves a window: a change that breaks every AOT-published application can merge before
  the publish-and-run cell sees it. This lint closes the window for the constructs whose damage is
  already documented, at the cost of a grep.

  It is deliberately small. A static check cannot decide whether an application publishes under
  NativeAOT -- if it could, PMC-050 would not have needed a publish-and-run -- so it does not try. It
  bans three specific things that have already cost this repository real time:

    MetadataToken   ILC keeps no metadata tokens. `MemberInfo.MetadataToken` throws
                    InvalidOperationException("There is no metadata token available for the given
                    member"). Four sites used it to recover declaration order; the mapping compiler
                    adopted it on 2026-08-06 and from that day every AOT-published Koan application
                    died on the first entity it mapped, five weeks before anyone noticed (PMC-049).
                    Ask Koan.Core.Reflection.DeclarationOrder instead -- it returns the token where
                    the runtime has one, and a stable constant where it does not.

    (dynamic)       The Microsoft.CSharp runtime binder cannot dispatch under AOT. ARCH-0093 4 records
                    that the failure surfaces two ways -- a RuntimeBinderException for a generic
                    argument, and an opaque ArgumentNullException("key") from the binder's own
                    ExpressionTreeCallRewriter for a non-generic one -- which is precisely why the
                    grep, and not the error text, is the reliable tripwire.

    MakeGenericMethod / MakeGenericType
                    A generic closed at run time has native code under NativeAOT only when every type
                    argument is a reference type (the closed generic shares the canonical
                    System.__Canon body). Over a value type -- an `Entity<long|int|Guid>` key, an enum,
                    an int element -- ILC must have compiled that exact instantiation ahead of time, and
                    nothing told it to. ARCH-0150 found 25 sites closing over an Entity key and 8 over
                    other value types; every value-keyed Entity failed under NativeAOT while every
                    string-keyed one stayed green. Every remaining site is on the allowlist below with
                    the reason every type argument is a reference type. A new site fails here until it
                    is routed through the Entity's generated operations (`EntityShape.Accept` with an
                    `IEntityKeyVisitor<TResult>`, or a key-erased `EntityShape` member such as
                    `EntityDescriptor.ParseKey` / `GetRepositoryUntyped`) or justified on the allowlist.

  Prose is not code: lines that are comments are skipped, so an ADR reference or an XML doc remark may
  still name any of these constructs.

.PARAMETER Path
  Root to scan. Defaults to src/ -- the framework, which is what ends up inside somebody's binary.

.PARAMETER SelfTest
  Prove the reflective-generic rule fires: scan a scratch tree holding one un-allowlisted
  `MakeGenericMethod` and one commented mention, and exit 0 only when exactly the code line is rejected.

.EXAMPLE
  pwsh scripts/aot-lint.ps1
  pwsh scripts/aot-lint.ps1 -SelfTest
#>
[CmdletBinding()]
param(
    [string]$Path,
    [switch]$SelfTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot

# The one file allowed to ask for a metadata token: it owns the fallback every other caller goes through.
$sanctioned = @('DeclarationOrder.cs')

$rules = @(
    @{
        Name    = 'MetadataToken'
        Pattern = '\bMetadataToken\b'
        Fix     = 'Use Koan.Core.Reflection.DeclarationOrder.Of(member) - ILC keeps no metadata tokens (PMC-049).'
    },
    @{
        Name    = '(dynamic)'
        Pattern = '\(\s*dynamic\s*\)'
        Fix     = 'Call the method directly - the C# runtime binder cannot dispatch under AOT (ARCH-0093 4).'
    }
)

$reflectiveGenericName = 'MakeGenericMethod/MakeGenericType'
$reflectiveGenericPattern = '\bMakeGeneric(Method|Type)\s*\('
$reflectiveGenericFix = 'Route (TEntity, TKey) work through EntityShape.Accept(IEntityKeyVisitor<TResult>) or a key-erased ' +
    'EntityShape member (GetRepositoryUntyped) or EntityDescriptor.ParseKey; close nothing over a key or value type. If every type ' +
    'argument is provably a reference type, add an allowlist entry in scripts/aot-lint.ps1 saying why System.__Canon ' +
    'applies (ARCH-0150).'

# ---------------------------------------------------------------------------------------------------------------
# ARCH-0150 allowlist: every MakeGenericMethod / MakeGenericType that may remain in src/.
#
# Path is relative to the repository root; Call is a fragment of the exact call line; Why says why every type
# argument is a reference type, so the closed generic shares the canonical System.__Canon code ILC always
# compiles. RequiredGuard, when present, is source text the file must still contain for the reason to hold.
# An entry whose site is gone fails the lint, so the list stays the exact inventory.
#
# Deliberately NOT listed (removed in v2.1 Stabilization Wave S-B, WP-S3; the lint rejects any return):
# the key closes in Koan.Web EntityEndpointService (TypedEntityEndpointService<,>), GovernedRelationshipExpander
# (three sites), KoanWebHelpers, SentEmptyCollectionBinderProvider;
# Koan.Web.Extensions GenericControllers (entity + key definition); Koan.Mcp RequestTranslator (PatchPayload<TKey>)
# and McpAiWorkExecutor; Koan.Cache EntityCacheEvictionCoordinator and CacheRepositoryDecorator
# (CachedRepository<,>); Koan.Data.Analytics AnalyticsRepositoryResolver. Koan.AI AiCache's Get/Set close over the
# cached value type T was replaced by the two string-only closes listed below.
# ---------------------------------------------------------------------------------------------------------------
$allowlist = @(
    # Koan.Core
    @{ Path = 'src/Koan.Core/Hosting/Registry/RegistryManifestLoader.cs'; Call = '.MakeGenericMethod(targetType)'
       Why = 'IContributeTo<TTarget> targets are mutable contribution targets (AiProviderContributionTarget, ScopeContributionTarget: sealed classes); a struct target would lose every contribution. The generator emits the static closure; this is the manifest-loader fallback.' }
    @{ Path = 'src/Koan.Core/ServiceCollectionDecoratorExtensions.cs'; Call = 'decoratorOpenGeneric.MakeGenericType(genericArgs)'
       Why = 'Open-generic TryDecorate refuses value-type generic arguments when dynamic code is unavailable; under NativeAOT it closes only over reference types (System.__Canon).'
       RequiredGuard = 'if (!RuntimeFeature.IsDynamicCodeSupported && Array.Exists(genericArgs, static t => t.IsValueType))' }

    # Koan.Data.Core
    @{ Path = 'src/Koan.Data.Core/Composition/DataApplicationManifest.cs'; Call = 'typeof(DataEntityRootAccessor<>).MakeGenericType(root)'
       Why = 'Closed over the Entity root type alone (a reference type), and only for a string key.' }
    @{ Path = 'src/Koan.Data.Core/Lexical/LexicalRoutes.cs'; Call = '.MakeGenericMethod(type)'
       Why = 'ResolveProviderOf<TEntity> is closed over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Data.Core/Mapping/Runtime/StructuredValuePlan.cs'; Call = 'typeof(List<>).MakeGenericType(element)'
       Why = 'Reached only for a reference-type element; value-type elements take MaterializeValueCollection.'
       RequiredGuard = 'if (element.IsValueType) return MaterializeValueCollection(effective, element, converted);' }
    @{ Path = 'src/Koan.Data.Core/Mapping/Runtime/StructuredValuePlan.cs'; Call = 'typeof(IEnumerable<>).MakeGenericType(element)'
       Why = 'Reached only for a reference-type element; value-type elements take MaterializeValueCollection.'
       RequiredGuard = 'if (element.IsValueType) return MaterializeValueCollection(effective, element, converted);' }
    @{ Path = 'src/Koan.Data.Core/Model/EntityShape.cs'; Call = 'typeof(EntityShape<>).MakeGenericType(entityType)'
       Why = 'Closed over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Data.Core/Model/EntityShape.cs'; Call = 'typeof(EntityOperations<,>).MakeGenericType(typeof(TEntity), Descriptor.KeyType)'
       Why = 'Not reference-only: the reflective fallback for an Entity the registry generator did not see. A value-type key without dynamic code is refused first with the missing generator wiring, so under NativeAOT it runs only for a reference-type key.'
       RequiredGuard = 'RefuseReflectiveOperations(typeof(TEntity), Descriptor.KeyType, RuntimeFeature.IsDynamicCodeSupported)' }
    @{ Path = 'src/Koan.Data.Core/Polymorphism/EntityJsonConverter.cs'; Call = 'typeof(EntityPolymorphicConverter<>).MakeGenericType(typeToConvert)'
       Why = 'Closed over an Entity family type alone (a reference type).' }

    # Koan.AI: the optional Koan.Cache bridge, resolved by name because Koan.AI does not reference Koan.Cache.Abstractions.
    @{ Path = 'src/Koan.AI/Caching/AiCache.cs'; Call = 'getAsyncMethod.MakeGenericMethod(typeof(string))'
       Why = 'ICacheReader.Get<string>: closed over string alone (a reference type), once per process; the AI result travels as JSON text.' }
    @{ Path = 'src/Koan.AI/Caching/AiCache.cs'; Call = 'setAsyncMethod.MakeGenericMethod(typeof(string))'
       Why = 'ICacheWriter.Set<string>: closed over string alone (a reference type), once per process; the AI result travels as JSON text.' }

    # Koan.Canon / Koan.Canon.Web: canon models derive from CanonEntity (a class).
    @{ Path = 'src/Koan.Canon/Composition/CanonCompositionCompiler.cs'; Call = 'ConfigureModelMethod.MakeGenericMethod(model.ModelType)'
       Why = 'ConfigureModel<TModel> where TModel : CanonEntity, new() - a reference type.' }
    @{ Path = 'src/Koan.Canon/Diagnostics/CanonHoldsHealthContributor.cs'; Call = '.MakeGenericMethod(model.ModelType)'
       Why = 'Closed over the canon model alone (TModel : CanonEntity, new()) - a reference type.' }
    @{ Path = 'src/Koan.Canon/Initialization/CanonModule.cs'; Call = 'typeof(CanonStage<>).MakeGenericType(model'
       Why = 'CanonStage<TModel> over a canon model (CanonEntity) - a reference type.' }
    @{ Path = 'src/Koan.Canon.Web/Initialization/CanonWebModule.cs'; Call = 'AddGenericControllerMethod.MakeGenericMethod(modelType)'
       Why = 'Closed over the canon model alone (CanonEntity) - a reference type.' }

    # Koan.Communication: TEntity : class, IEntity and TEvent : class on every closed definition.
    @{ Path = 'src/Koan.Communication/Runtime/CommunicationHandlerCatalog.cs'; Call = 'typeof(LambdaEventAdapter<,>).MakeGenericType(r.Model, r.Event)'
       Why = 'LambdaEventAdapter<TEntity, TEvent> where TEntity : class, IEntity where TEvent : class.' }
    @{ Path = 'src/Koan.Communication/Runtime/EventHandlerBinding.cs'; Call = 'typeof(Bound<,>).MakeGenericType(entityType, eventType)'
       Why = 'Bound<TEntity, TEvent> where TEntity : class, IEntity where TEvent : class.' }
    @{ Path = 'src/Koan.Communication/Runtime/TransportReceiverBinding.cs'; Call = 'typeof(Bound<>).MakeGenericType(entityType)'
       Why = 'Bound<TEntity> where TEntity : class, IEntity.' }

    # Koan.Data.AI: every closed method is constrained TEntity : class, IEntity<string>.
    @{ Path = 'src/Koan.Data.AI/EntityHybridSearchProvider.cs'; Call = 'IsAvailableMethod.MakeGenericMethod(type)'
       Why = 'IsVectorAvailable<TEntity> where TEntity : class, IEntity<string>, new().' }
    @{ Path = 'src/Koan.Data.AI/EntityHybridSearchProvider.cs'; Call = 'SearchCoreMethod.MakeGenericMethod(type)'
       Why = 'SearchCore<TEntity> where TEntity : class, IEntity<string>, new().' }
    @{ Path = 'src/Koan.Data.AI/EntitySemanticSearchProvider.cs'; Call = 'SearchCoreMethod.MakeGenericMethod(type)'
       Why = 'SearchCore<TEntity> where TEntity : class, IEntity<string>, new().' }
    @{ Path = 'src/Koan.Data.AI/Initialization/DataAiModule.cs'; Call = 'method.MakeGenericMethod(entityType)'
       Why = 'Per-entity registration closed over TEntity : class, IEntity<string>.' }
    @{ Path = 'src/Koan.Data.AI/Initialization/DataAiModule.cs'; Call = 'typeof(EmbedJob<>).MakeGenericType(entityType)'
       Why = 'EmbedJob<TEntity> over an embedded Entity (a reference type).' }
    @{ Path = 'src/Koan.Data.AI/Initialization/DataAiModule.cs'; Call = 'typeof(MediaAnalysisJob<>).MakeGenericType(entityType)'
       Why = 'MediaAnalysisJob<TEntity> over a media Entity (a reference type).' }
    @{ Path = 'src/Koan.Data.AI/PlaybookJob.cs'; Call = 'ExecuteTypedMethod.MakeGenericMethod(key.Playbook, key.Input, key.Output, key.LoadEntity)'
       Why = 'Typed Enqueue calls register static delegates in DispatchCache; the cold-rehydration fallback refuses value-type arguments without dynamic code, so under NativeAOT it closes only over reference types.'
       RequiredGuard = 'if (!RuntimeFeature.IsDynamicCodeSupported && (key.Playbook.IsValueType || key.Input.IsValueType || key.Output.IsValueType || key.LoadEntity.IsValueType))' }
    @{ Path = 'src/Koan.Data.AI/Workers/EmbeddingWorker.cs'; Call = '?.MakeGenericMethod(entityType)'
       Why = 'Worker methods are constrained TEntity : class, IEntity<string>.' }
    @{ Path = 'src/Koan.Data.AI/Workers/MediaAnalysisExecutor.cs'; Call = 'ExecuteUnderstandCoreMethod.MakeGenericMethod(targetType)'
       Why = 'Closed over the [Understand<T>] target type alone; value-type targets are refused first when dynamic code is unavailable.'
       RequiredGuard = 'if (!RuntimeFeature.IsDynamicCodeSupported && target.TargetType.IsValueType)' }

    # Koan.Data.Analytics.Web
    @{ Path = 'src/Koan.Data.Analytics.Web/Controllers/AnalyticsAccessGuard.cs'; Call = 'AuthorizeAndScopeReadTypedMethod.MakeGenericMethod(type)'
       Why = 'Closed over the Entity type alone (a reference type); the key never appears.' }

    # Koan.Jobs
    @{ Path = 'src/Koan.Jobs/JobTypeBinding.cs'; Call = '.MakeGenericMethod(workType)'
       Why = 'BindGeneric<T> where T : Entity, IKoanJob<T> - a reference type.' }

    # Koan.Mcp: every closed definition takes the Entity type alone.
    @{ Path = 'src/Koan.Mcp/Execution/EndpointToolExecutor.cs'; Call = 'typeof(IEntityEndpointService<>).MakeGenericType(registration.EntityType)'
       Why = 'IEntityEndpointService<TEntity> over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Mcp/Execution/EndpointToolExecutor.cs'; Call = '.MakeGenericMethod(registration.EntityType)'
       Why = 'Closed over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Mcp/Execution/RequestTranslator.cs'; Call = 'typeof(EntityUpsertRequest<>).MakeGenericType(registration.EntityType)'
       Why = 'EntityUpsertRequest<TEntity> over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Mcp/Execution/RequestTranslator.cs'; Call = 'typeof(EntityUpsertManyRequest<>).MakeGenericType(registration.EntityType)'
       Why = 'EntityUpsertManyRequest<TEntity> over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Mcp/Execution/RequestTranslator.cs'; Call = 'typeof(EntityPatchRequest<>).MakeGenericType(registration.EntityType)'
       Why = 'EntityPatchRequest<TEntity> over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Mcp/Execution/RequestTranslator.cs'; Call = 'typeof(EntityTransitionRequest<>).MakeGenericType(registration.EntityType)'
       Why = 'EntityTransitionRequest<TEntity> over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Mcp/Execution/RequestTranslator.cs'; Call = 'typeof(List<>).MakeGenericType(entityType)'
       Why = 'List<TEntity> over the Entity type (a reference type).' }

    # Koan.Media.Web / Koan.Storage / Koan.Web.Sse: Entity type alone.
    @{ Path = 'src/Koan.Media.Web/Routing/MediaSourceDiscovery.cs'; Call = 'typeof(MediaEntitySource<>).MakeGenericType('
       Why = 'MediaEntitySource<TEntity> over a media Entity (a reference type).' }
    @{ Path = 'src/Koan.Storage/Initialization/StorageBlobGcContributor.cs'; Call = '.MakeGenericMethod(typeof(TEntity))'
       Why = 'Configure<TEntity> where TEntity : class.' }
    @{ Path = 'src/Koan.Web.Sse/StreamChangesEndpointContributor.cs'; Call = 'typeof(EntityStreamHandler<>).MakeGenericType(entityType)'
       Why = 'EntityStreamHandler<TEntity> over the Entity type alone (a reference type).' }

    # Koan.Web / Koan.Web.Extensions
    @{ Path = 'src/Koan.Web/Authorization/AccessProjection.cs'; Call = 'typeof(Envelope<>).MakeGenericType(payloadType)'
       Why = 'Value-type payloads take non-generic ValueAccessEnvelope; Envelope<T> runs only for reference-type payloads (System.__Canon) so FieldAccessResultFilter sees static type closure.'
       RequiredGuard = 'if (payloadType.IsValueType)' }
    @{ Path = 'src/Koan.Web/Controllers/CommandEndpointRegistry.cs'; Call = 'typeof(CommandEndpointController<,>).MakeGenericType(commandType, resultType)'
       Why = 'TCommand is constrained to class and value-type TResult is refused when dynamic code is unavailable; under NativeAOT it closes only over reference types (System.__Canon).'
       RequiredGuard = 'if (resultType.IsValueType && !RuntimeFeature.IsDynamicCodeSupported)' }
    @{ Path = 'src/Koan.Web/Controllers/EntityOperation.cs'; Call = 'typeof(Koan.Data.Core.Querying.Keyset<>).MakeGenericType(entity)'
       Why = 'Keyset<TEntity> over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Web/Initialization/WebModule.cs'; Call = 'typeof(Authorization.EntityAccess<>).MakeGenericType(entity)'
       Why = 'EntityAccess<TEntity> over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Web/Transformers/Initialization/WebTransformersBootstrap.cs'; Call = 'regMi.MakeGenericMethod(entityType)'
       Why = 'RegisterEnricher<TEntity> over the Entity type alone (a reference type).' }
    @{ Path = 'src/Koan.Web/Transformers/Initialization/WebTransformersBootstrap.cs'; Call = 'regMi.MakeGenericMethod(entityType, shapeType)'
       Why = 'Value-type entity or shape is refused before MakeGenericMethod when dynamic code is unavailable; under NativeAOT both arguments are reference types (System.__Canon).'
       RequiredGuard = 'if ((entityType.IsValueType || shapeType.IsValueType) && !RuntimeFeature.IsDynamicCodeSupported)' }
    @{ Path = 'src/Koan.Web.Extensions/GenericControllers/GenericControllers.cs'; Call = 'r.GenericDefinition.MakeGenericType(r.EntityType)'
       Why = 'Single-parameter controller definition closed over the Entity type alone (a reference type).' }
)

# ---------------------------------------------------------------------------------------------------------------
# Known hazards (ratified in ARCH-0150): all 7 v2.1 non-Entity hazards were eliminated or guarded in v2.2 Track V1.
# ---------------------------------------------------------------------------------------------------------------
$knownHazards = @()

function Get-RepoRelativePath {
    param([string]$FullName, [string]$ScanRoot)
    $anchor = if ($FullName.StartsWith($repoRoot, [StringComparison]::OrdinalIgnoreCase)) { $repoRoot } else { $ScanRoot }
    return $FullName.Substring($anchor.Length).TrimStart('\', '/').Replace('\', '/')
}

function Invoke-AotLintScan {
    param(
        [string]$ScanRoot,
        [object[]]$Allowed,
        [object[]]$Hazards,
        [bool]$CheckStale
    )

    $violations = New-Object System.Collections.Generic.List[string]
    $warnings = New-Object System.Collections.Generic.List[string]
    $used = New-Object System.Collections.Generic.HashSet[object]
    $scanned = 0
    $entries = @($Allowed) + @($Hazards)

    foreach ($file in Get-ChildItem -Path $ScanRoot -Recurse -Filter *.cs -File) {
        if ($file.FullName -match '[\\/](bin|obj)[\\/]') { continue }
        $relative = Get-RepoRelativePath -FullName $file.FullName -ScanRoot $ScanRoot
        $isSanctioned = $sanctioned -contains $file.Name
        $scanned++

        $lines = [System.IO.File]::ReadAllLines($file.FullName)
        $source = $null
        $lineNumber = 0
        foreach ($line in $lines) {
            $lineNumber++
            $trimmed = $line.TrimStart()
            # Prose is not code. A doc comment or an ADR reference may name any of these constructs.
            if ($trimmed.StartsWith('//') -or $trimmed.StartsWith('*') -or $trimmed.StartsWith('/*')) { continue }

            if (-not $isSanctioned) {
                foreach ($rule in $rules) {
                    if ($line -match $rule.Pattern) {
                        $violations.Add("$relative`:$lineNumber  $($rule.Name)  $($rule.Fix)`n      $($line.Trim())")
                    }
                }
            }

            if ($line -notmatch $reflectiveGenericPattern) { continue }

            $entry = $entries | Where-Object { $_.Path -eq $relative -and $line.Contains($_.Call, [StringComparison]::Ordinal) } |
                Select-Object -First 1
            if ($null -eq $entry) {
                $violations.Add("$relative`:$lineNumber  $reflectiveGenericName  $reflectiveGenericFix`n      $($line.Trim())")
                continue
            }

            if ($entry.ContainsKey('RequiredGuard')) {
                if ($null -eq $source) { $source = [string]::Join("`n", $lines) }
                if (-not $source.Contains($entry.RequiredGuard, [StringComparison]::Ordinal)) {
                    $violations.Add("$relative`:$lineNumber  $reflectiveGenericName  allowlisted only behind '$($entry.RequiredGuard)', which is gone. $reflectiveGenericFix`n      $($line.Trim())")
                    continue
                }
            }

            [void]$used.Add($entry)
            if (@($Hazards) -contains $entry) {
                $warnings.Add("$relative`:$lineNumber  known value-type hazard: $($entry.Why)`n      $($line.Trim())")
            }
        }
    }

    if ($CheckStale) {
        foreach ($entry in $entries) {
            if (-not $used.Contains($entry)) {
                $violations.Add("$($entry.Path)  stale aot-lint entry: no line contains '$($entry.Call)'. Remove it from scripts/aot-lint.ps1 so the list stays the exact inventory (ARCH-0150).")
            }
        }
    }

    return [pscustomobject]@{ Violations = $violations; Warnings = $warnings; Scanned = $scanned }
}

if ($SelfTest) {
    $scratch = Join-Path ([System.IO.Path]::GetTempPath()) ("koan-aot-lint-selftest-" + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $scratch -Force | Out-Null
    try {
        $probe = @(
            'namespace Probe;',
            'public static class Probe',
            '{',
            '    // MakeGenericMethod( in a comment is prose and must not fire.',
            '    public static object Close(System.Reflection.MethodInfo m, System.Type key) => m.MakeGenericMethod(key);',
            '}'
        )
        [System.IO.File]::WriteAllLines((Join-Path $scratch 'Probe.cs'), $probe)
        $result = Invoke-AotLintScan -ScanRoot $scratch -Allowed @() -Hazards @() -CheckStale $false
        $fired = @($result.Violations | Where-Object { $_ -like "Probe.cs:5 *$reflectiveGenericName*" })
        if ($result.Violations.Count -eq 1 -and $fired.Count -eq 1) {
            Write-Host 'aot-lint self-test: OK - an un-allowlisted MakeGenericMethod is rejected with file:line and the fix; the comment is skipped'
            exit 0
        }
        Write-Host "aot-lint self-test: FAILED - expected exactly one $reflectiveGenericName violation at Probe.cs:5, got $($result.Violations.Count)" -ForegroundColor Red
        foreach ($v in $result.Violations) { Write-Host "  - $v" -ForegroundColor Red }
        exit 1
    }
    finally {
        Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (-not $Path) { $Path = Join-Path $repoRoot 'src' }
if (-not (Test-Path $Path)) { Write-Host "aot-lint: nothing to scan at $Path"; exit 0 }
$scanRoot = (Resolve-Path $Path).ProviderPath
# The inventory describes src/ as a whole; a narrower -Path cannot judge whether an entry went stale.
$checkStale = [string]::Equals($scanRoot.TrimEnd('\', '/'), (Join-Path $repoRoot 'src'), [StringComparison]::OrdinalIgnoreCase)

$result = Invoke-AotLintScan -ScanRoot $scanRoot -Allowed $allowlist -Hazards $knownHazards -CheckStale $checkStale

foreach ($w in $result.Warnings) { Write-Host "aot-lint: WARNING $w" -ForegroundColor Yellow }

if ($result.Violations.Count -gt 0) {
    Write-Host "aot-lint: $($result.Violations.Count) AOT-hostile construct(s) in $($result.Scanned) file(s)" -ForegroundColor Red
    foreach ($v in $result.Violations) { Write-Host "  - $v" -ForegroundColor Red }
    Write-Host ''
    Write-Host 'These compile and pass every test on the JIT, and break the published binary at runtime.' -ForegroundColor Red
    Write-Host 'scripts/aot-verify.ps1 reproduces the real failure.' -ForegroundColor Red
    exit 1
}

Write-Host "aot-lint: OK - no MetadataToken, (dynamic), or un-allowlisted MakeGenericMethod/MakeGenericType in $($result.Scanned) source file(s) under $Path ($($result.Warnings.Count) known value-type hazard site(s) reported above)"
exit 0
