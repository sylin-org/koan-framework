using AwesomeAssertions;
using Xunit;

namespace Koan.Data.AI.Tests;

public sealed class EmbeddingFacetSignatureSpec
{
    [Fact]
    public void Changing_a_facet_outside_the_embedding_text_changes_the_content_signature()
    {
        var metadata = EmbeddingMetadata.Resolve<TestDocument>();
        var before = new TestDocument { Title = "t", Content = "c", ViewCount = 1 };
        var after = new TestDocument { Title = "t", Content = "c", ViewCount = 2 };

        var first = EmbeddingWriter.Describe(before, metadata);
        var second = EmbeddingWriter.Describe(after, metadata);

        second.Text.Should().Be(first.Text);
        second.Signature.Should().NotBe(first.Signature);
    }

    [Fact]
    public void An_entity_with_unchanged_text_and_facets_keeps_its_content_signature()
    {
        var metadata = EmbeddingMetadata.Resolve<TestDocument>();

        var first = EmbeddingWriter.Describe(new TestDocument { Title = "t", Content = "c", ViewCount = 1 }, metadata);
        var second = EmbeddingWriter.Describe(new TestDocument { Title = "t", Content = "c", ViewCount = 1 }, metadata);

        second.Signature.Should().Be(first.Signature);
    }
}
