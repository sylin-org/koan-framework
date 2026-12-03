using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Koan.Core.Logging;
using DataConfiguration = Koan.Data.Core.Infrastructure.ConfigurationConstants;

namespace Koan.Data.Adapters.Configuration;

/// <summary>
/// Base configurator for data adapter options that centralizes configuration key resolution and its logging.
/// </summary>
/// <typeparam name="TOptions">The adapter-specific options type</typeparam>
public abstract class AdapterOptionsConfigurator<TOptions> : IConfigureOptions<TOptions>
    where TOptions : class
{
    protected IConfiguration Configuration { get; }
    protected ILogger? Logger { get; }

    /// <summary>
    /// Provider name used for configuration key resolution (e.g., "Mongo", "Couchbase")
    /// </summary>
    protected abstract string ProviderName { get; }

    protected AdapterOptionsConfigurator(IConfiguration config, ILogger? logger)
    {
        Configuration = config;
        Logger = logger;
    }

    public void Configure(TOptions options)
    {
        KoanLog.ConfigDebug(Logger, LogActions.ConfigurationLifecycle, LogOutcomes.Start, ("provider", ProviderName));

        ConfigureProviderSpecific(options);

        KoanLog.ConfigDebug(Logger, LogActions.ConfigurationLifecycle, LogOutcomes.Complete, ("provider", ProviderName));
    }

    /// <summary>
    /// Override to implement provider-specific configuration logic.
    /// </summary>
    /// <param name="options">The adapter options to configure</param>
    protected abstract void ConfigureProviderSpecific(TOptions options);

    /// <summary>
    /// Helper method for provider-specific configuration key resolution
    /// </summary>
    protected T ReadProviderConfiguration<T>(T defaultValue, params string[] keys)
    {
        var providerKeys = new string[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            providerKeys[i] = keys[i].Replace("{Provider}", ProviderName);
        }

        // Use the overload that takes params string[]
        if (typeof(T) == typeof(string))
        {
            var defaultString = defaultValue as string;
            var result = Koan.Core.Configuration.ReadFirst(Configuration, providerKeys) ?? defaultString;
            return (T)(object)(result ?? "");
        }
        else if (typeof(T) == typeof(int))
        {
            var result = Koan.Core.Configuration.ReadFirst(Configuration, (int)(object)defaultValue!, providerKeys);
            return (T)(object)result;
        }
        else if (typeof(T) == typeof(bool))
        {
            var result = Koan.Core.Configuration.ReadFirst(Configuration, (bool)(object)defaultValue!, providerKeys);
            return (T)(object)result;
        }
        else
        {
            // Fallback - try to read as string and convert
            var stringResult = Koan.Core.Configuration.ReadFirst(Configuration, defaultValue?.ToString() ?? "", providerKeys);
            try
            {
                return (T)Convert.ChangeType(stringResult, typeof(T));
            }
            catch
            {
                return defaultValue;
            }
        }
    }

    /// <summary>
    /// Report a provider-owned configuration decision through Koan's safe structured logging boundary.
    /// </summary>
    protected void LogConfiguration(
        LogLevel level,
        string outcome,
        params (string Key, object? Value)[] context)
        => Log(level, LogActions.ConfigurationDecision, outcome, context);

    /// <summary>
    /// Report a provider-owned discovery decision through Koan's safe structured logging boundary.
    /// </summary>
    protected void LogDiscovery(
        LogLevel level,
        string outcome,
        params (string Key, object? Value)[] context)
        => Log(level, LogActions.DiscoveryDecision, outcome, context);

    private void Log(
        LogLevel level,
        string action,
        string outcome,
        (string Key, object? Value)[] context)
    {
        var withProvider = new (string Key, object? Value)[context.Length + 1];
        withProvider[0] = ("provider", ProviderName);
        context.CopyTo(withProvider, 1);

        switch (level)
        {
            case LogLevel.Trace:
            case LogLevel.Debug:
                KoanLog.ConfigDebug(Logger, action, outcome, withProvider);
                break;
            case LogLevel.Information:
                KoanLog.ConfigInfo(Logger, action, outcome, withProvider);
                break;
            case LogLevel.Warning:
                KoanLog.ConfigWarning(Logger, action, outcome, withProvider);
                break;
            case LogLevel.Error:
            case LogLevel.Critical:
                KoanLog.ConfigError(Logger, action, outcome, withProvider);
                break;
            case LogLevel.None:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(level), level, "Unsupported adapter log level.");
        }
    }

    private static class LogActions
    {
        public const string ConfigurationLifecycle = "adapter.config.lifecycle";
        public const string ConfigurationDecision = "adapter.config.decision";
        public const string DiscoveryDecision = "adapter.discovery.decision";
    }

    protected static class LogOutcomes
    {
        public const string Start = "start";
        public const string Complete = "complete";
    }

}
