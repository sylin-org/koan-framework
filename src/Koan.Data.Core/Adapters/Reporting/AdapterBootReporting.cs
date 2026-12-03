using System;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Provenance;

namespace Koan.Data.Adapters.Reporting;

/// <summary>
/// Centralized utilities for consistent adapter boot report generation.
/// Eliminates duplicate boot reporting patterns across data adapters.
/// </summary>
public static class AdapterBootReporting
{
    /// <summary>
    /// Reports connection string information with appropriate security redaction.
    /// Handles the common pattern of reporting connection details while protecting sensitive data.
    /// </summary>
    /// <param name="module">The provenance module writer</param>
    /// <param name="moduleName">The adapter module name</param>
    /// <param name="connectionString">The connection string to report</param>
    /// <param name="settingName">Optional custom setting name (defaults to "ConnectionString")</param>
    public static void ReportConnectionString(
        this ProvenanceModuleWriter module,
        string moduleName,
        string connectionString,
        string settingName = "ConnectionString")
    {
        var redactedConnectionString = Koan.Core.Redactor.DeIdentify(connectionString);
        module.AddSetting($"{moduleName}:{settingName}", redactedConnectionString);
    }

    /// <summary>
    /// Reports database/bucket/collection information with consistent naming.
    /// Standardizes how adapters report their storage target information.
    /// </summary>
    /// <param name="module">The provenance module writer</param>
    /// <param name="moduleName">The adapter module name</param>
    /// <param name="database">Database name (can be null)</param>
    /// <param name="container">Container/bucket/collection name (can be null)</param>
    /// <param name="scope">Scope/schema name (can be null)</param>
    public static void ReportStorageTargets(
        this ProvenanceModuleWriter module,
        string moduleName,
        string? database = null,
        string? container = null,
        string? scope = null)
    {
        if (!string.IsNullOrWhiteSpace(database))
            module.AddSetting($"{moduleName}:Database", database);

        if (!string.IsNullOrWhiteSpace(container))
            module.AddSetting($"{moduleName}:Container", container);

        if (!string.IsNullOrWhiteSpace(scope))
            module.AddSetting($"{moduleName}:Scope", scope ?? "<default>");
    }

    /// <summary>
    /// Reports timeout and performance-related settings with consistent formatting.
    /// Centralizes how adapters report their operational timeouts and limits.
    /// </summary>
    /// <param name="module">The provenance module writer</param>
    /// <param name="moduleName">The adapter module name</param>
    /// <param name="queryTimeout">Query timeout (can be null)</param>
    /// <param name="connectionTimeout">Connection timeout (can be null)</param>
    /// <param name="retryCount">Retry attempts (can be null)</param>
    public static void ReportPerformanceSettings(
        this ProvenanceModuleWriter module,
        string moduleName,
        TimeSpan? queryTimeout = null,
        TimeSpan? connectionTimeout = null,
        int? retryCount = null)
    {
        if (queryTimeout.HasValue)
            module.AddSetting($"{moduleName}:QueryTimeout",
                queryTimeout.Value.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));

        if (connectionTimeout.HasValue)
            module.AddSetting($"{moduleName}:ConnectionTimeout",
                connectionTimeout.Value.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));

        if (retryCount.HasValue)
            module.AddSetting($"{moduleName}:RetryCount",
                retryCount.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

}
