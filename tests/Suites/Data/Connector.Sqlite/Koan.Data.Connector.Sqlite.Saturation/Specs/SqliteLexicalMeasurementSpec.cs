using System.Diagnostics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Lexical;
using Microsoft.Data.Sqlite;

namespace Koan.Data.Connector.Sqlite.Saturation.Specs;

/// <summary>
/// DATA-0175 / DATA-0159 measured: a two-term lexical query over one hundred thousand rows of an FTS5 external-content
/// index answers a bounded, ranked page. The Contract suite proves the index, its triggers and the page bounds on a few
/// rows; this spec reports build and query time at real size (TEST-0004 Saturation tier).
/// </summary>
public sealed class SqliteLexicalMeasurementSpec(SqliteFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqliteFixture>(fixture, output)
{
    public sealed class Post : Entity
    {
        [Searchable] public string Title { get; set; } = "";
        [Searchable] public string Body { get; set; } = "";
    }

    private static ILexicalSearchRepository<Post, string> Fts()
        => Data<Post, string>.As<ILexicalSearchRepository<Post, string>>()!;

    [Fact(DisplayName = "Sqlite: a two-term query over one hundred thousand rows answers a bounded page")]
    public async Task Measured_a_two_term_query_over_one_hundred_thousand_rows()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("lexical-measure"));
        string[] words =
        [
            "copper", "lantern", "harbor", "quartz", "meadow", "cinder", "violet", "anchor", "basalt", "ember",
            "falcon", "glacier", "hollow", "ivory", "juniper", "kestrel", "lumen", "marble", "nectar", "orchid"
        ];
        var random = new Random(20261029);
        var rows = new List<Post>(5_000);
        var build = Stopwatch.StartNew();
        for (var index = 0; index < 100_000; index++)
        {
            rows.Add(new Post
            {
                Id = $"post-{index:D6}",
                Title = $"{words[random.Next(words.Length)]} {words[random.Next(words.Length)]}",
                Body = string.Join(' ', Enumerable.Range(0, 12).Select(__ => words[random.Next(words.Length)]))
            });
            if (rows.Count < 5_000) continue;
            await Post.UpsertMany(rows);
            rows.Clear();
        }
        build.Stop();

        var cold = Stopwatch.StartNew();
        var first = await Post.Search("copper lantern", 20);
        cold.Stop();
        var warm = Stopwatch.StartNew();
        var again = await Post.Search("copper lantern", 20);
        warm.Stop();
        var status = await Fts().Status();

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder(Fixture.ConnectionString) { Pooling = false }.ToString());
        await connection.OpenAsync();
        await using var version = connection.CreateCommand();
        version.CommandText = "SELECT sqlite_version() || ' fts5=' || (SELECT count(*) FROM pragma_compile_options WHERE compile_options = 'ENABLE_FTS5')";
        var engine = (string?)await version.ExecuteScalarAsync();

        Output.WriteLine($"lexical.measurement rows={status.Rows} indexed={status.Indexed} current={status.Current}");
        Output.WriteLine($"lexical.measurement build-ms={build.ElapsedMilliseconds} first-page-ms={cold.ElapsedMilliseconds} second-page-ms={warm.ElapsedMilliseconds} matches={first.Count}/{again.Count}");
        Output.WriteLine($"lexical.measurement engine={engine} file-system={new DriveInfo(Path.GetPathRoot(Fixture.DatabasePath)!).DriveFormat} database={Fixture.DatabasePath}");
        first.Should().HaveCount(20);
        status.Current.Should().BeTrue();
    }
}
