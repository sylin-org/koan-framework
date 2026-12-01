using Koan.Benchmarks.Harness;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Benchmarks.Model;

/// <summary>
/// The search corpus with explicit <c>[Searchable]</c> fields: on SQLite, <c>Article.Search(...)</c> takes the native
/// FTS5 tier (an external-content index kept in step by triggers) and ranks with FTS5's own BM25.
/// </summary>
[Storage(Name = BenchmarkConstants.Search.SearchableTable)]
public class Article : Entity
{
    [Searchable(Weight = 2.0)]
    public string Title { get; set; } = "";

    [Searchable]
    public string Body { get; set; } = "";
}
