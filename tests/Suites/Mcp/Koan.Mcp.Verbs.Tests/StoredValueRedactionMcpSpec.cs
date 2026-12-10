using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Model;
using Koan.Mcp.Execution;
using Koan.Web.Endpoints;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Koan.Testing.Shared;

namespace Koan.Mcp.Verbs.Tests;

/// <summary>The forum host, with a source of its own holding a table a foreign writer filled, and every log line captured.</summary>
public sealed class StoredValueRedactionMcpFixture : ForumFixture, IAsyncLifetime
{
    /// <summary>The source <see cref="StoredRedactionFlag"/> lives on. Only this host configures it, and the Entity offers no
    /// write tool, so no other host of this assembly ever resolves its route.</summary>
    public const string Source = "StoredRedaction";

    /// <summary>The unrecognized stored token: the spirit of a stray <c>'Q'</c>, spelled so it cannot appear by accident.</summary>
    public const string Token = "QZ7Q";

    public const string Unrecognized = "flag-1";
    public const string Recognized = "flag-2";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"koan-verbs-stored-redaction-{Guid.CreateVersion7():n}.db");
    private readonly CapturedLogs _logs = new();

    public StoredValueRedactionMcpFixture()
    {
        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE stored_redaction_flags (
                id TEXT NOT NULL PRIMARY KEY,
                active TEXT NOT NULL
            );
            INSERT INTO stored_redaction_flags (id, active) VALUES
                ('{Unrecognized}', '{Token}'),
                ('{Recognized}', 'Y');
            """;
        command.ExecuteNonQuery();
    }

    private string ConnectionString => $"Data Source={_path};Pooling=False";

    /// <summary>Every line any logger of the host has written so far.</summary>
    public IReadOnlyList<string> LogLines => _logs.Lines;

    protected override Dictionary<string, string?> Settings() => new()
    {
        [$"Koan:Data:Sources:{Source}:Adapter"] = "sqlite",
        [$"Koan:Data:Sources:{Source}:ConnectionString"] = ConnectionString,
        [$"Koan:Data:Sources:{Source}:StorageLifecycle"] = StorageLifecycle.External.ToString(),
    };

    protected override void Compose(IServiceCollection services)
    {
        services.AddSingleton<ILoggerProvider>(_logs);
        services.AddLogging(logging => logging.AddFilter<CapturedLogs>(null, LogLevel.Trace));
    }

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            KoanTestFolder.DeleteDatabase(file);
    }

    /// <summary>Every line any logger of the host writes, with its exception (inner chain included) and its structured values.</summary>
    private sealed class CapturedLogs : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();

        public IReadOnlyList<string> Lines => _lines.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturedLogger(_lines, categoryName);

        public void Dispose()
        {
        }

        private sealed class CapturedLogger(ConcurrentQueue<string> lines, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                    ? string.Join(" ", pairs.Select(static pair => $"{pair.Key}={pair.Value}"))
                    : "";
                lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {values} {exception}");
            }
        }
    }
}

/// <summary>
/// DATA-0183 (04 sections 2 and 8): the MCP door of a stored value the declared encoding does not recognize. The get tool
/// answers <c>execution_error</c>, whose text is the exception message, and the executor logs the exception; neither the
/// result nor any log line carries the value, because the <see cref="Koan.Data.Abstractions.StoredValueException"/> message
/// names the row key and the column and keeps the value only in its <c>StoredValue</c>.
/// </summary>
public sealed class StoredValueRedactionMcpSpec(StoredValueRedactionMcpFixture forum) : IClassFixture<StoredValueRedactionMcpFixture>
{
    private const string Sam = "sam";

    private string GetTool => forum.Services.GetRequiredService<McpEntityRegistry>().Registrations
        .Single(static registration => registration.EntityType == typeof(StoredRedactionFlag))
        .Tools.Single(static tool => tool.Operation == EntityEndpointOperationKind.GetById && !tool.IsSemanticSearch && !tool.IsSearch)
        .Name;

    [Fact]
    public async Task The_get_tool_over_an_unrecognized_stored_value_is_an_execution_error_and_neither_the_result_nor_a_log_carries_the_value()
    {
        var recognized = await forum.Tool(GetTool, new JsonObject { ["id"] = StoredValueRedactionMcpFixture.Recognized }, Sam);
        recognized.Failed.Should().BeFalse(recognized.ToString());
        JsonNode.Parse(recognized.Text)!["active"]!.GetValue<bool>().Should().BeTrue("'Y' is the declared token for true");

        var body = await forum.RawBody(GetTool, new JsonObject { ["id"] = StoredValueRedactionMcpFixture.Unrecognized }, Sam);
        var result = JsonNode.Parse(body)!["result"]!;

        result["isError"]?.GetValue<bool>().Should().BeTrue(body);
        result["_meta"]!["errorCode"]!.GetValue<string>().Should().Be(McpErrorCodes.ExecutionError, body);
        result["content"]![0]!["text"]!.GetValue<string>().Should()
            .Contain(SchemaInvestigationCodes.StoredValueUnrecognized, "the error text is the decode failure's message")
            .And.Contain(StoredValueRedactionMcpFixture.Unrecognized, "the message names the row key");

        body.Should().NotContainEquivalentOf(StoredValueRedactionMcpFixture.Token, "an MCP result carries the exception message, which never holds the value");
        var lines = forum.LogLines;
        lines.Should().Contain(line => line.Contains(SchemaInvestigationCodes.StoredValueUnrecognized, StringComparison.Ordinal),
            "the executor logs the failure it answers");
        lines.Should().NotContain(line => line.Contains(StoredValueRedactionMcpFixture.Token, StringComparison.OrdinalIgnoreCase),
            "no log line may carry a stored row value");
    }
}

/// <summary>A boolean a foreign writer stores as a Y/N token, bound column by column on a source of its own.</summary>
[Mcp(Name = "stored_redaction_flag", Description = "A flag stored as a Y/N token", AllowMutations = false)]
[DataSource(StoredValueRedactionMcpFixture.Source)]
[Storage(Name = "stored_redaction_flags", Layout = StorageLayout.Columns)]
public sealed class StoredRedactionFlag : Entity
{
    [Stored(True = "Y", False = "N")]
    public bool Active { get; set; }
}
