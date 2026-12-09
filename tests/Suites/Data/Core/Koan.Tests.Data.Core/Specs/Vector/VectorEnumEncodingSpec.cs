using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Filtering;
using Koan.Data.Vector;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Vector;

/// <summary>
/// V1: vector metadata is written and filtered through one enum encoding, <see cref="EnumStorageEncoding"/>,
/// the name entity storage uses, so an enum metadata filter meets the value that was stored.
/// </summary>
public sealed class VectorEnumEncodingSpec
{
    public enum Stage { Draft = 3, Published = 7 }

    public sealed class Meta
    {
        public Stage Stage { get; set; } = Stage.Published;
    }

    [Fact]
    public void Written_enum_metadata_equals_the_enum_value_a_filter_compares()
    {
        var materializer = new VectorMetadataMaterializer(Options.Create(new VectorDefaultsOptions()));
        var stored = materializer.Materialize(new Meta())!.Properties.Single(p => p.Name == nameof(Meta.Stage)).Value;

        var filter = VectorFilterReader.Read(new Dictionary<string, object?> { [nameof(Meta.Stage)] = Stage.Published });
        var field = filter.Should().BeOfType<FieldFilter>().Subject;
        var compared = field.Value.Should().BeOfType<FilterValue.Scalar>().Subject.Value;

        stored.Should().Be(compared);
        stored.Should().Be(EnumStorageEncoding.Format(Stage.Published));
    }
}
