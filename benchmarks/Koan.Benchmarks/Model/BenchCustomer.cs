using Koan.Benchmarks.Harness;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Benchmarks.Model;

/// <summary>
/// The http-pipeline Entity: a <c>[Pii]</c> email that the wire policy redacts from every REST answer, and a
/// <c>[Version]</c> concurrency token that <c>EntityController</c> projects as the <c>ETag</c>.
/// </summary>
[Storage(Name = BenchmarkConstants.Http.KoanTable)]
public class BenchCustomer : Entity
{
    public string Name { get; set; } = "";

    [Pii(Wire = WirePolicy.Redact)]
    public string Email { get; set; } = "";

    public int Tier { get; set; }

    [Version]
    public long Version { get; set; }
}
