using System.Text.RegularExpressions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Relational.Linq;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

[Storage(Name = SqlitePrefixRangeSpec.Root)]
public class PrefixProbe : Entity
{
    public string Label { get; set; } = "";
}

/// <summary>
/// Dogfood #19: an ordinal <c>StartsWith</c> compiles to the half-open range <c>[prefix, upper)</c>, which SQLite answers
/// with a B-tree search over the primary key, where <c>substr(...) = ...</c> could only scan the table. The range must
/// keep exactly the rows the ordinal oracle and the old <c>substr</c> form keep, across a prefix that is a whole key, case,
/// accented text, a supplementary code point, the step over the surrogate block and U+FFFF.
///
/// <para>The plan is read from the predicate the connector's own dialect writes (the internal dialect, reached by name
/// because the connector exposes no internals to its tests), over the table a real <c>AddKoan()</c> host created; the
/// results are read through <c>Query</c> on that host.</para>
/// </summary>
public sealed class SqlitePrefixRangeSpec
{
    internal const string Root = "KOAN_PREFIX_PROBE";
    private const string DialectType = "Koan.Data.Connector.Sqlite.Runtime.SqliteDialect";
    private const string IdRead = "koan_row.\"Id\"";

    private static readonly string[] Keys =
    [
        "google.", "google.com", "google.co.uk", "google", "googlex", "Google.com", "goog", "a", "b",
        "\u00E9t\u00E9", "\u00E9t\u00E9.fr", "\u00E9tz",
        "z\uD83D\uDE00", "z\uD83D\uDE00x", "z\uD83D\uDE01", "zz",
        "k\uD7FF", "k\uD7FFx", "k\uE000",
        "\uFFFF", "\uFFFFa", "\uFFFE",
    ];

    public static TheoryData<string> Prefixes() => new()
    {
        "google.", "google.com", "google", "g", "G", "a",
        "\u00E9t\u00E9", "z\uD83D\uDE00", "k\uD7FF", "\uFFFF", "\uFFFE", "zz", "nomatch",
    };

    private static string NewFile() =>
        Path.Combine(Path.GetTempPath(), $"koan-sqlite-prefix-{Guid.CreateVersion7():n}.db");

    private static Task<IntegrationHost> Boot(string file) => KoanIntegrationHost.Configure()
        .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={file}",
        })
        .ConfigureServices(services => services.AddKoan())
        .StartAsync(TestContext.Current.CancellationToken);

    private static SqliteConnection Raw(string file)
    {
        var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        return connection;
    }

    private static void Delete(string file)
    {
        SqliteConnection.ClearAllPools();
        foreach (var path in new[] { file, file + "-wal", file + "-shm", file + "-journal" })
            if (File.Exists(path)) File.Delete(path);
    }

    private static ILinqSqlDialect Dialect() =>
        (ILinqSqlDialect)Activator.CreateInstance(
            typeof(SqliteOptions).Assembly.GetType(DialectType, throwOnError: true)!)!;

    /// <summary>The StartsWith predicate the dialect writes for <paramref name="prefix"/>, and the values it bound.</summary>
    private static (string Sql, List<object?> Parameters) StartsWith(string prefix)
    {
        var dialect = Dialect();
        var parameters = new List<object?>();
        var sql = dialect.StringMatch(IdRead, FilterOperator.StartsWith, prefix, value =>
        {
            parameters.Add(value);
            return dialect.Parameter(parameters.Count - 1);
        });
        return (sql, parameters);
    }

    private static string Table(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND instr(name, @root) = 1";
        command.Parameters.AddWithValue("@root", Root);
        var tables = new List<string>();
        using (var reader = command.ExecuteReader())
            while (reader.Read()) tables.Add(reader.GetString(0));
        tables.Should().ContainSingle("the host provisions the probe's one table at boot");
        return tables[0];
    }

    private static List<string> Ids(SqliteConnection connection, string table, string predicate, IReadOnlyList<object?> parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT koan_row.\"Id\" FROM \"{table.Replace("\"", "\"\"")}\" AS koan_row WHERE {predicate}";
        for (var index = 0; index < parameters.Count; index++)
            command.Parameters.AddWithValue($"@p{index}", parameters[index] ?? DBNull.Value);
        var ids = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetString(0));
        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    private static async Task<string> Seed(string file)
    {
        await using (var host = await Boot(file))
            await PrefixProbe.UpsertMany(Keys.Select(static key => new PrefixProbe { Id = key, Label = key }));
        SqliteConnection.ClearAllPools();
        using var connection = Raw(file);
        return Table(connection);
    }

    [Fact(DisplayName = "Sqlite: StartsWith on the key searches the primary key instead of scanning the table")]
    public async Task StartsWith_on_the_key_searches_the_primary_key()
    {
        var file = NewFile();
        try
        {
            var table = await Seed(file);
            var (predicate, parameters) = StartsWith("google.");

            using var connection = Raw(file);
            using var explain = connection.CreateCommand();
            explain.CommandText = "EXPLAIN QUERY PLAN SELECT koan_row.\"Id\", koan_row.\"Json\" " +
                                  $"FROM \"{table.Replace("\"", "\"\"")}\" AS koan_row WHERE {predicate}";
            for (var index = 0; index < parameters.Count; index++)
                explain.Parameters.AddWithValue($"@p{index}", parameters[index] ?? DBNull.Value);
            var details = new List<string>();
            using (var reader = explain.ExecuteReader())
                while (reader.Read()) details.Add(reader.GetString(3));

            details.Should().Contain(
                detail => Regex.IsMatch(detail, @"^SEARCH .*USING (PRIMARY KEY|(COVERING )?INDEX)", RegexOptions.IgnoreCase),
                $"a prefix is a key range; before the fix substr() forced a full scan. Plan: {string.Join(" | ", details)}");
            details.Should().NotContain(
                detail => detail.StartsWith("SCAN", StringComparison.OrdinalIgnoreCase),
                "no part of the prefix match may read the whole table");

            Ids(connection, table, predicate, parameters).Should().Equal("google.", "google.co.uk", "google.com");
        }
        finally
        {
            Delete(file);
        }
    }

    [Theory(DisplayName = "Sqlite: the StartsWith range keeps exactly the rows the ordinal oracle and substr keep")]
    [MemberData(nameof(Prefixes))]
    public async Task The_range_keeps_exactly_the_ordinal_rows(string prefix)
    {
        var file = NewFile();
        try
        {
            var table = await Seed(file);
            var oracle = Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal).ToList();

            using (var connection = Raw(file))
            {
                var (predicate, parameters) = StartsWith(prefix);
                Ids(connection, table, predicate, parameters).Should().Equal(oracle, "the dialect's predicate for '{0}'", prefix);
                Ids(connection, table, "(substr(koan_row.\"Id\", 1, length(@p0)) = @p0)", [prefix])
                    .Should().Equal(oracle, "the substr form it replaces, for '{0}'", prefix);
            }

            await using var host = await Boot(file);
            var queried = (await PrefixProbe.Query(probe => probe.Id.StartsWith(prefix)))
                .Select(static probe => probe.Id).Order(StringComparer.Ordinal).ToList();
            queried.Should().Equal(oracle, "Query(StartsWith) through the host, for '{0}'", prefix);
        }
        finally
        {
            Delete(file);
        }
    }
}
