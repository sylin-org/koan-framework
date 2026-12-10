namespace Koan.Core.Infrastructure;

// Centralized constants across the Koan platform
public static class Constants
{
    public static class Composition
    {
        public const string ModuleManifestResourceName = "koan.modules.manifest";
        public const string ReferenceManifestResourceName = "koan.references.manifest";
        public const string ReferenceManifestRequiredMetadataName = "KoanSemanticActivationManifest";
        public const string ModuleIdentityMetadataName = "KoanModuleIdentity";

        /// <summary>The checked-in exposure the host compares itself with at boot, beside <c>koan.lock.json</c> (ARCH-0155).</summary>
        public const string ExposureFileName = "koan.exposure.json";
    }

    public static class Semantics
    {
        public static class Reasons
        {
            public const string ModuleContributionFailed = "module-contribution-failed";
        }
    }

    public static class Diagnostics
    {
        public const int FactSchemaVersion = 2;

        public static class Codes
        {
            public const string ModuleActivated = "koan.bootstrap.module.activated";
            public const string ModuleRejected = "koan.bootstrap.module.rejected";
            public const string SemanticComponentActive = "koan.semantic.component.active";
            public const string SemanticComponentInactive = "koan.semantic.component.inactive";
            public const string SemanticComponentRejected = "koan.semantic.component.rejected";
            public const string SemanticContributionApplied = "koan.semantic.contribution.applied";
            public const string ScopeDimensionsActive = "koan.scope.dimensions.active";
            public const string ScopeRealizationActive = "koan.scope.realization.active";
            public const string ScopeRealizationRejected = "koan.scope.realization.rejected";
            public const string CollectionFailed = "koan.diagnostics.collection.failed";
            public const string NodeStatus = "koan.node.status";
            public const string ElectionSelected = "koan.composition.election.selected";
            public const string LockfileMatched = "koan.composition.lockfile.matched";
            public const string LockfileDrifted = "koan.composition.lockfile.drifted";
            public const string LockfileMissing = "koan.composition.lockfile.missing";
            public const string ExposureObserved = "koan.composition.exposure";
            public const string ExposureMatched = "koan.composition.exposure.matched";
            public const string ExposureDrifted = "koan.composition.exposure.drifted";
            public const string ServiceDiscovery = "koan.discovery.service";
        }

        public static class Reasons
        {
            public const string ModuleActivationFailed = "module-activation-failed";
            public const string ReporterFailed = "reporter-failed";
            public const string LockfileMatched = "lockfile-matched";
            public const string LockfileDrifted = "lockfile-drifted";
            public const string LockfileMissing = "lockfile-missing";
            public const string ExposureObserved = "exposure-observed";
            public const string ExposureMatched = "exposure-matched";
            public const string ExposureDrifted = "exposure-drifted";
            public const string DiscoverySelected = "discovery-selected";
            public const string DiscoveryFailed = "discovery-failed";
            public const string DiscoveryAdapterMissing = "discovery-adapter-missing";
            public const string SemanticContributionApplied = "semantic-contribution-applied";
            public const string ScopeCompiled = "scope-compiled";
            public const string ScopeRealizationInstalled = "scope-realization-installed";
            public const string ScopeRealizationConflict = "scope-realization-conflict";
            public const string ScopeRealizationMissing = "scope-realization-missing";
        }
    }

    public static class Configuration
    {
        public static class Koan
        {
            public const string AllowMagicInProduction = "Koan:AllowMagicInProduction";

            /// <summary>The consent a Production host gives to an Entity's removal any caller may reach (ARCH-0155).</summary>
            public const string AllowOpenRemove = "Koan:Web:Authorization:AllowOpenRemove";

            /// <summary>Environment names this application adds to the recognised lower environments (a list).</summary>
            public const string EnvironmentLower = "Koan:Environment:Lower";
        }

        public static class Orchestration
        {
            public const string ForceOrchestrationMode = "Koan:Orchestration:ForceOrchestrationMode";
        }

        public static class Discovery
        {
            public const string DisableAutomatic = "Koan:Discovery:DisableAutomatic";
            /// <summary>Consent to adopt a loopback or Docker-host address by automatic discovery in Production.</summary>
            public const string AllowLocalInProduction = "Koan:Discovery:AllowLocalInProduction";
        }

        public static class Election
        {
            /// <summary>The host's residency posture for automatic provider election (<c>Memory</c> or <c>Durable</c>).</summary>
            public const string Residency = "Koan:Election:Residency";
        }

        public static class Observability
        {
            public const string Section = "Koan:Observability";
        }

        public static class Otel
        {
            public static class Exporter
            {
                public static class Otlp
                {
                    public const string Endpoint = "OTEL:EXPORTER:OTLP:ENDPOINT";
                    public const string Headers = "OTEL:EXPORTER:OTLP:HEADERS";
                }
            }
        }

        public static class Env
        {
            public const string DotnetEnvironment = "DOTNET:ENVIRONMENT";
            public const string AspNetCoreEnvironment = "ASPNETCORE:ENVIRONMENT";
            public const string DotnetRunningInContainer = "DOTNET:RUNNING:IN:CONTAINER";
            public const string KubernetesServiceHost = "KUBERNETES:SERVICE:HOST";
            public const string KubernetesServicePort = "KUBERNETES:SERVICE:PORT";
            public const string Ci = "CI";
            public const string TfBuild = "TF:BUILD";

            // Docker Compose Environment Variables
            public const string ComposeProjectName = "COMPOSE:PROJECT:NAME";
            public const string ComposeService = "COMPOSE:SERVICE";
            public const string ComposeContainerName = "COMPOSE:CONTAINER:NAME";

            // Aspire Environment Variables
            public const string AspireResourceName = "ASPIRE:RESOURCE:NAME";
            public const string AspireUrls = "ASPIRE:URLS";
            public const string AspireAllowUnsecuredTransport = "ASPIRE:ALLOW:UNSECURED:TRANSPORT";

            // Koan Orchestration Session Management
            public const string KoanSessionId = "KOAN:SESSION:ID";
        }


    }
}
