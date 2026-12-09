using AwesomeAssertions;
using Koan.Data.Abstractions.Capabilities;
using Xunit;

namespace Koan.Data.Filtering.Tests;

/// <summary>
/// Specs for <see cref="DataCapabilities.For"/>: it returns the capabilities a pipeline bound for its route, and an
/// empty set for anything that did not bind any. It never reads an object's interfaces.
/// </summary>
public class CapabilityResolverTests
{
    private sealed class BoundRepo : IHasDataCapabilities
    {
        public DataCapabilities Capabilities { get; } = new() { Owner = "data.bound", Query = true, BulkWrite = true, MaxWriteItems = 50 };
    }

    [Fact]
    public void DataCapabilities_For_returns_the_bound_capabilities()
    {
        var caps = DataCapabilities.For(new BoundRepo());
        caps.Query.Should().BeTrue();
        caps.BulkWrite.Should().BeTrue();
        caps.MaxWriteItems.Should().Be(50);
        caps.Owner.Should().Be("data.bound");
    }

    [Fact]
    public void DataCapabilities_For_renames_the_owner_when_asked()
        => DataCapabilities.For(new BoundRepo(), "data.renamed").Owner.Should().Be("data.renamed");

    [Fact]
    public void DataCapabilities_For_returns_empty_when_source_bound_no_capabilities()
    {
        var caps = DataCapabilities.For(new object(), "data.none");
        caps.AllCapabilityIds().Should().BeEmpty();
        caps.Owner.Should().Be("data.none");
    }
}
