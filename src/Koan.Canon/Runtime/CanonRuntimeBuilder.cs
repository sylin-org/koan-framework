using System;
using System.Collections.Generic;
using System.Linq;
using Koan.Canon;

namespace Koan.Canon;

/// <summary>
/// Builder that composes pipelines and default behaviours for the canon runtime.
/// </summary>
internal sealed class CanonRuntimeBuilder
{
    private CanonizationOptions _defaultOptions = CanonizationOptions.Default;
    private readonly Dictionary<Type, ICanonPipelineDescriptor> _descriptors = new();
    private ICanonPersistence _persistence = new DefaultCanonPersistence();
    private ICanonAuditSink _auditSink = new DefaultCanonAuditSink();
    private CanonGatewayCatalog _gateways = CanonGatewayCatalog.Create();

    /// <summary>
    /// Configures default options used when callers do not supply explicit overrides.
    /// </summary>
    public CanonRuntimeBuilder ConfigureDefaultOptions(Func<CanonizationOptions, CanonizationOptions> configure)
    {
        if (configure is null)
        {
            throw new ArgumentNullException(nameof(configure));
        }

        _defaultOptions = configure(_defaultOptions.Copy());
        return this;
    }

    /// <summary>
    /// Configures the pipeline contributors for a canonical entity type.
    /// Subsequent invocations replace the previous configuration for the same type.
    /// </summary>
    public CanonRuntimeBuilder ConfigurePipeline<TModel>(Action<CanonPipelineBuilder<TModel>> configure)
        where TModel : CanonEntity, new()
    {
        if (configure is null)
        {
            throw new ArgumentNullException(nameof(configure));
        }

        var builder = new CanonPipelineBuilder<TModel>();
        configure(builder);
        _descriptors[typeof(TModel)] = builder.Build();
        return this;
    }

    /// <summary>
    /// Overrides the persistence strategy used by the runtime.
    /// </summary>
    public CanonRuntimeBuilder UsePersistence(ICanonPersistence persistence)
    {
        _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
        return this;
    }

    /// <summary>
    /// Configures the audit sink used when canonical models opt into auditing.
    /// </summary>
    public CanonRuntimeBuilder UseAuditSink(ICanonAuditSink auditSink)
    {
        _auditSink = auditSink ?? throw new ArgumentNullException(nameof(auditSink));
        return this;
    }

    /// <summary>
    /// Supplies the canon rules and observers the runtime runs: the host's declared catalog. A builder that is not
    /// given one runs no gateway rules.
    /// </summary>
    public CanonRuntimeBuilder UseGateways(CanonGatewayCatalog gateways)
    {
        _gateways = gateways ?? throw new ArgumentNullException(nameof(gateways));
        return this;
    }

    /// <summary>
    /// Builds the runtime configuration object that can be registered in DI.
    /// </summary>
    public CanonRuntimeConfiguration BuildConfiguration()
    {
        var descriptors = new Dictionary<Type, ICanonPipelineDescriptor>(_descriptors);
        var metadata = descriptors.ToDictionary(static pair => pair.Key, static pair => pair.Value.Metadata);
        return new CanonRuntimeConfiguration(_defaultOptions.Copy(), descriptors, metadata, _persistence, _auditSink, _gateways);
    }

    /// <summary>
    /// Builds a runtime instance using the configured pipelines.
    /// </summary>
    public CanonRuntime Build()
        => new(BuildConfiguration());
}
