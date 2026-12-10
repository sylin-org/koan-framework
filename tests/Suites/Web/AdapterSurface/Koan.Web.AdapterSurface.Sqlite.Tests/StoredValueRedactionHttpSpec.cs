using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Koan.Testing.Shared;

namespace Koan.Web.AdapterSurface.Sqlite.Tests;

/// <summary>
/// DATA-0183 (04 sections 2 and 8): a stored value the declared encoding does not recognize fails the read, and the value
/// reaches neither the HTTP answer nor any log line. Koan.Web copies an <see cref="InvalidOperationException"/> message into
/// a Problem and every logger writes an exception with its inner chain, so the redaction is the
/// <see cref="StoredValueException"/> message rule: row key and column in the message, the value only in
/// <see cref="StoredValueException.StoredValue"/>.
/// </summary>
public sealed class StoredValueRedactionHttpSpec : IAsyncLifetime
{
    /// <summary>The unrecognized stored token: the spirit of a stray <c>'Q'</c>, spelled so it cannot appear by accident.</summary>
    private const string Token = "QZ7Q";

    private const string Unrecognized = "flag-1";
    private const string Recognized = "flag-2";
    private const string Flags = "/api/stored-redaction-flags";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"koan-surface-stored-redaction-{Guid.CreateVersion7():N}.db");
    private readonly CapturedLogs _logs = new();
    private IHost? _host;
    private HttpClient? _client;

    private string ConnectionString => $"Data Source={_path};Pooling=False";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client => _client ?? throw new InvalidOperationException("The redaction host is not started.");

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync()
    {
        await using (var connection = new SqliteConnection(ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                CREATE TABLE stored_redaction_flags (
                    id TEXT NOT NULL PRIMARY KEY,
                    active TEXT NOT NULL
                );
                INSERT INTO stored_redaction_flags (id, active) VALUES
                    ('{Unrecognized}', '{Token}'),
                    ('{Recognized}', 'Y');
                """;
            await command.ExecuteNonQueryAsync(Ct);
        }

        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Development",
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = ConnectionString,
            ["Koan:Data:Sqlite:ConnectionString"] = ConnectionString,
            // The assembly's controllers come with this one, and ArchivedLedger lives on the archive source.
            [$"Koan:Data:Sources:{SqliteAdapterFactory.Archive}:Adapter"] = "sqlite",
            [$"Koan:Data:Sources:{SqliteAdapterFactory.Archive}:ConnectionString"] = ConnectionString,
            ["Koan:Data:Sqlite:DdlPolicy"] = "AutoCreate",
            ["Koan:BackgroundServices:Enabled"] = "false",
        };

        var builder = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                web.UseEnvironment("Development");
                web.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
                web.ConfigureServices(services =>
                {
                    services.AddSingleton<ILoggerProvider>(_logs);
                    services.AddLogging(logging => logging.AddFilter<CapturedLogs>(null, LogLevel.Trace));
                    services.AddKoan();
                    services.AddKoanControllersFrom<StoredRedactionFlagsController>();
                });
                web.Configure(_ => { });
            });

        _host = await builder.StartAsync(Ct);
        _client = _host.GetTestClient();
        _client.BaseAddress = new Uri("http://localhost");
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            KoanTestFolder.DeleteDatabase(file);
    }

    [Fact]
    public async Task A_list_over_an_unrecognized_stored_value_fails_and_neither_the_answer_nor_a_log_carries_the_value()
    {
        var answer = await Get(Flags);

        answer.Succeeded.Should().BeFalse("the page holds a row whose stored token the declared encoding does not recognize");
        Redacted(answer.Text);
    }

    [Fact]
    public async Task A_read_by_key_of_an_unrecognized_stored_value_fails_and_neither_the_answer_nor_a_log_carries_the_value()
    {
        var recognized = await Get($"{Flags}/{Recognized}");
        recognized.Succeeded.Should().BeTrue(recognized.Text);
        JsonNode.Parse(recognized.Body)!["active"]!.GetValue<bool>().Should().BeTrue("'Y' is the declared token for true");

        var answer = await Get($"{Flags}/{Unrecognized}");

        answer.Succeeded.Should().BeFalse("the row's stored token is neither 'Y' nor 'N' and no Fallback is declared");
        Redacted(answer.Text);
    }

    [Fact]
    public async Task The_value_stays_on_the_exception_for_an_application_catch_and_never_in_its_message()
    {
        using var scope = AppHost.PushScope(_host!.Services);
        var read = () => StoredRedactionFlag.Get(Unrecognized, Ct);

        var failure = (await read.Should().ThrowAsync<StoredValueException>()).Which;

        failure.StoredValue.Should().Be(Token);
        failure.RowKey.Should().Be(Unrecognized);
        failure.Code.Should().Be(SchemaInvestigationCodes.StoredValueUnrecognized);
        failure.Message.Should().Contain(Unrecognized).And.NotContain(Token, "the message reaches Problems, MCP results and logs");
        failure.ToString().Should().NotContain(Token, "every logger writes the exception with its inner chain");
    }

    /// <summary>The answer and every captured log line name the decode failure and never carry the stored token.</summary>
    private void Redacted(string answer)
    {
        var lines = _logs.Lines;
        (answer + Environment.NewLine + string.Join(Environment.NewLine, lines)).Should()
            .Contain(SchemaInvestigationCodes.StoredValueUnrecognized, "the failure is the decode of the stored value");
        answer.Should().NotContainEquivalentOf(Token, "a Problem carries the exception message, which never holds the value");
        lines.Should().NotContain(line => line.Contains(Token, StringComparison.OrdinalIgnoreCase), "no log line may carry a stored row value");
    }

    /// <summary>One GET: whether it succeeded, its status, headers and body, or the failure the test server surfaced.</summary>
    private async Task<(bool Succeeded, string Body, string Text)> Get(string path)
    {
        try
        {
            using var response = await Client.GetAsync(path, Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);
            return (response.IsSuccessStatusCode, body, $"{(int)response.StatusCode} {response.Headers} {response.Content.Headers} {body}");
        }
        catch (Exception thrown) when (thrown is not OperationCanceledException)
        {
            // A test server answers an exception the pipeline did not handle by throwing it to the client.
            return (false, "", thrown.ToString());
        }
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

/// <summary>A boolean a foreign writer stores as a Y/N token, bound column by column.</summary>
[Storage(Name = "stored_redaction_flags", Layout = StorageLayout.Columns)]
public sealed class StoredRedactionFlag : Entity
{
    [Stored(True = "Y", False = "N")]
    public bool Active { get; set; }
}

[Route("api/stored-redaction-flags")]
public sealed class StoredRedactionFlagsController : EntityController<StoredRedactionFlag>;
