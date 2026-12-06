using System.Data.Common;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Routes;

namespace Koan.Data.Relational.Execution;

/// <summary>
/// Single layer-owned <see cref="IAdapterProbe"/> over <see cref="IRelationalConnector"/> and
/// <see cref="IRelationalDialect"/> (Rel §5, RL7). File stores verify the target file or nearest existing directory
/// ancestor without creating files or directories; existing stores and server targets run the probe statement
/// through a <see cref="ConnectionUse.ReadOnly"/> connection and map native failures through the dialect's
/// <see cref="FailureMap"/> with credentials redacted.
/// </summary>
public sealed class RelationalProbe(
    IRelationalConnector connector,
    IRelationalDialect dialect,
    Func<string, RelationalRoute> resolveRoute,
    string probeSql = "SELECT 1",
    Func<DbConnection, CancellationToken, ValueTask<string?>>? describeReached = null) : IAdapterProbe
{
    public RelationalProbe(
        IRelationalConnector connector,
        IRelationalDialect dialect,
        Func<RelationalRoute> resolveRoute,
        string probeSql = "SELECT 1",
        Func<DbConnection, CancellationToken, ValueTask<string?>>? describeReached = null)
        : this(
            connector,
            dialect,
            _ => (resolveRoute ?? throw new ArgumentNullException(nameof(resolveRoute)))(),
            probeSql,
            describeReached)
    {
    }

    private readonly IRelationalConnector _connector = connector ?? throw new ArgumentNullException(nameof(connector));
    private readonly IRelationalDialect _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
    private readonly Func<string, RelationalRoute> _resolveRoute = resolveRoute ?? throw new ArgumentNullException(nameof(resolveRoute));
    private readonly string _probeSql = string.IsNullOrWhiteSpace(probeSql)
        ? throw new ArgumentException("Probe SQL must not be blank.", nameof(probeSql))
        : probeSql;
    private readonly Func<DbConnection, CancellationToken, ValueTask<string?>>? _describeReached = describeReached;

    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{_dialect.ProviderName} probe did not answer in the time given.",
                $"Ensure {_dialect.ProviderName} is running and reachable.");
        }

        RelationalRoute resolved;
        try
        {
            resolved = _resolveRoute(route);
        }
        catch (OperationCanceledException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{_dialect.ProviderName} probe did not answer in the time given.",
                $"Ensure {_dialect.ProviderName} is running and reachable.");
        }
        catch (Exception error) when (error is ArgumentException or FormatException or InvalidOperationException)
        {
            return ProbeResult.Failed(
                AdapterReason.Misconfigured,
                $"Route configuration for '{_dialect.ProviderName}' is invalid: {Redactor.DeIdentify(error.Message)}",
                $"Correct the {_dialect.ProviderName} connection string configuration.");
        }

        if (resolved.Local is { IsInMemory: false } local)
        {
            if (Directory.Exists(local.Path))
            {
                return ProbeResult.Failed(
                    AdapterReason.Misconfigured,
                    $"{_dialect.ProviderName} database path '{local.Path}' points to an existing directory.",
                    "Configure ConnectionString to a database file path.");
            }

            if (!File.Exists(local.Path))
                return ProbeMissingFileDirectory(local.Path);
        }

        try
        {
            await using var connection = await _connector.Open(resolved, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = _probeSql;
            _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            var detail = _describeReached is null
                ? null
                : await _describeReached(connection, ct).ConfigureAwait(false);
            return ProbeResult.Reached(
                detail ?? $"{_dialect.ProviderName} database answered a read-only probe.");
        }
        catch (OperationCanceledException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{_dialect.ProviderName} probe did not answer in the time given.",
                $"Ensure {_dialect.ProviderName} is running and reachable.");
        }
        catch (TimeoutException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{_dialect.ProviderName} probe timed out.",
                $"Ensure {_dialect.ProviderName} is running and reachable.");
        }
        catch (Exception error)
        {
            return ClassifyFailure(error);
        }
    }

    private ProbeResult ProbeMissingFileDirectory(string filePath)
    {
        var ancestor = Path.GetDirectoryName(filePath);
        while (!string.IsNullOrWhiteSpace(ancestor) && !Directory.Exists(ancestor))
        {
            if (File.Exists(ancestor))
            {
                return ProbeResult.Failed(
                    AdapterReason.Unreachable,
                    $"{_dialect.ProviderName} database path '{filePath}' cannot be reached beneath file '{ancestor}'.",
                    "Configure ConnectionString beneath an accessible directory.");
            }

            ancestor = Path.GetDirectoryName(ancestor);
        }

        if (string.IsNullOrWhiteSpace(ancestor))
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"No existing parent directory was found for {_dialect.ProviderName} database path '{filePath}'.",
                "Create a parent directory or configure a valid database file path.");
        }

        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(ancestor).GetEnumerator();
            _ = entries.MoveNext();
            return ProbeResult.Reached(
                $"The {_dialect.ProviderName} database directory '{ancestor}' is reachable; database file awaits provisioning.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{_dialect.ProviderName} ancestor directory '{ancestor}' cannot be read: {error.Message}",
                "Ensure the database directory or its parent directory is accessible.");
        }
    }

    private ProbeResult ClassifyFailure(Exception error)
    {
        var reason = error is ArgumentException or FormatException
            ? AdapterReason.Misconfigured
            : AdapterReason.Unreachable;
        if (_dialect.Store.Failures is { } map)
        {
            var meaning = map.Classify(error, out _);
            if (meaning.Kind != AdapterFailureKind.Unknown)
                reason = AdapterReason.From(meaning.Kind);
        }

        var message = $"{error.GetType().Name}: {Redactor.DeIdentify(error.Message)}";
        var correction = reason switch
        {
            AdapterReason.Misconfigured => $"Correct the {_dialect.ProviderName} connection string and configuration.",
            AdapterReason.Unauthenticated => $"Check the configured credentials for {_dialect.ProviderName}.",
            AdapterReason.MissingDependency => $"Provision the missing {_dialect.ProviderName} database or dependency.",
            _ => $"Ensure {_dialect.ProviderName} is reachable at the configured route."
        };
        return ProbeResult.Failed(reason, message, correction);
    }
}
