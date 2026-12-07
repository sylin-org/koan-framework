using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Engine-specific wire dialect for Lucene-backed search-engine vector connectors.</summary>
public interface ISearchEngineVectorDialect
{
    /// <summary>Human-readable engine display name for error messages (for example, "Elasticsearch" or "OpenSearch").</summary>
    string DisplayName { get; }

    /// <summary>Canonical Koan provider identifier (for example, "elasticsearch" or "opensearch").</summary>
    string ProviderName { get; }

    /// <summary>Maps a Koan <see cref="VectorMetric"/> to the engine's native metric or space-type token.</summary>
    string MapMetricToken(VectorMetric metric);

    /// <summary>Writes the complete index creation body including settings, mappings, and write alias.</summary>
    void WriteIndexDefinition(Utf8JsonWriter writer, VectorSpacePlan plan, string alias);

    /// <summary>Reads engine-specific vector mapping shape and dialect details from an existing index mapping.</summary>
    NativeShape DescribeEngineMapping(VectorSpacePlan plan, JsonElement meta, JsonElement properties);

    /// <summary>Appends engine-specific mapping mismatches to <paramref name="mismatches"/>.</summary>
    void ValidateEngineMapping(VectorSpacePlan plan, NativeShape found, IList<ShapeMismatch> mismatches);

    /// <summary>Writes the engine-specific kNN search request body.</summary>
    void WriteKnnSearchBody(
        Utf8JsonWriter writer,
        NearestRequest request,
        VectorSpace space,
        JsonObject? combinedFilter,
        int maxSearchCandidates);
}
