using Koan.Benchmarks.Harness;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Benchmarks.Model;

/// <summary>
/// The same corpus without <c>[Searchable]</c>: <c>ArticlePlain.Search(...)</c> takes Koan's portable tier, which
/// reads the candidate rows and ranks them in process with <c>Bm25Scorer</c> over every text property.
/// </summary>
[Storage(Name = BenchmarkConstants.Search.PlainTable)]
public class ArticlePlain : Entity
{
    public string Title { get; set; } = "";

    public string Body { get; set; } = "";
}
