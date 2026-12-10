using Koan.Core.Routes;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

/// <summary>
/// ARCH-0159: whether two SQLite paths are one store is the platform's answer, read from <see cref="LocalRoute"/>.
/// Where the file system tells <c>App.db</c> from <c>app.db</c> they are two stores with two identities; where it
/// folds case they are one. The connector no longer folds a path itself.
/// </summary>
public sealed class SqliteCaseDistinctStoreSpec
{
    [Fact]
    public void Two_paths_that_differ_only_by_letter_case_are_one_store_exactly_where_the_file_system_folds_case()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"koan-sqlite-case-{Guid.CreateVersion7():n}");
        var lower = LocalRoute.Of(Path.Combine(directory, "app.db"), "data/koan.sqlite");
        var mixed = LocalRoute.Of(Path.Combine(directory, "App.db"), "data/koan.sqlite");

        (lower.Identity == mixed.Identity).Should().Be(LocalRoute.FoldsCase);
        lower.Equals(mixed).Should().Be(LocalRoute.FoldsCase);
    }

    [Fact]
    public void A_configured_path_keeps_its_letter_case_and_the_default_is_lower_case()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"koan-sqlite-case-{Guid.CreateVersion7():n}");
        var configured = Path.Combine(directory, "Ledger.DB");

        LocalRoute.Of(configured, "data/koan.sqlite").Path.Should().Be(configured);
        LocalRoute.Of(null, "data/Koan.sqlite", directory).Path
            .Should().Be(Path.Combine(directory, ".koan", "data", "koan.sqlite"));
    }
}
