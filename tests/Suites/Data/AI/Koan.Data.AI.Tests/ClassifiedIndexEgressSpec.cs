using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Model;
using Xunit;

namespace Koan.Data.AI.Tests;

/// <summary>
/// SEC-0045 §3: the vector index asks the index egress question of the Entity's folded member policy. A classified or
/// privileged member reaches neither the vector metadata facets nor the embedding text; its neighbours do.
/// </summary>
public sealed class ClassifiedIndexEgressSpec
{
    public sealed class IndexedPatient : Entity
    {
        [Pii] public string Name { get; set; } = "";
        [Secret] public string ApiKey { get; set; } = "";
        [Privileged] public string Note { get; set; } = "";
        public string Ward { get; set; } = "";
    }

    private static IndexedPatient Patient() => new()
    {
        Name = "Ada Lovelace",
        ApiKey = "sk-hidden-1234",
        Note = "privileged-note",
        Ward = "3-West",
    };

    [Fact]
    public void A_classified_member_does_not_reach_the_vector_metadata_facets()
    {
        var facets = VectorFilterableMetadata.Extract(Patient())!;

        facets.Should().ContainKey(nameof(IndexedPatient.Ward));
        facets.Should().NotContainKey(nameof(IndexedPatient.Name));
        facets.Should().NotContainKey(nameof(IndexedPatient.ApiKey));
        facets.Should().NotContainKey(nameof(IndexedPatient.Note));
        facets.Values.OfType<string>().Should().NotContain(new[] { "Ada Lovelace", "sk-hidden-1234", "privileged-note" });
    }

    [Fact]
    public void A_classified_member_does_not_reach_the_vector_index_text()
    {
        var text = EmbeddingMetadata.Resolve(typeof(IndexedPatient)).BuildEmbeddingText(Patient());

        text.Should().Contain("3-West");
        text.Should().NotContain("Ada Lovelace").And.NotContain("sk-hidden-1234").And.NotContain("privileged-note");
    }

    [Fact]
    public void A_classified_member_is_not_a_vector_metadata_filter()
    {
        VectorFilterableMetadata.IsVectorMetadataFacet(typeof(IndexedPatient), FieldPath.Of(nameof(IndexedPatient.Ward)))
            .Should().BeTrue();
        VectorFilterableMetadata.IsVectorMetadataFacet(typeof(IndexedPatient), FieldPath.Of(nameof(IndexedPatient.Name)))
            .Should().BeFalse();
    }
}
