using System.Text.Json;
using Koan.Data.Vector.Abstractions;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Engine-specific wire dialect for Lucene-backed search-engine vector connectors.</summary>
public interface ISearchEngineVectorDialect
{
    /// <summary>Human-readable engine display name for error messages (for example, "Elasticsearch" or "OpenSearch").</summary>
    string DisplayName { get; }

    /// <summary>Canonical Koan provider identifier (for example, "elasticsearch" or "opensearch").</summary>
    string ProviderName { get; }

    /// <summary>Named <see cref="HttpClient"/> key registered in DI.</summary>
    string HttpClientName { get; }

    /// <summary>Relative readiness probe path.</summary>
    string HealthPath { get; }

    /// <summary>Maximum read-only request attempts on transient HTTP statuses.</summary>
    int MaxAttempts { get; }

    /// <summary>Base retry delay in milliseconds multiplied by attempt index.</summary>
    int RetryDelayMilliseconds { get; }

    /// <summary>Maps a Koan <see cref="VectorMetric"/> to the engine's native metric or space-type token.</summary>
    string MapMetricToken(VectorMetric metric);

    /// <summary>Writes the complete index creation body including settings, mappings, and write alias.</summary>
    void WriteIndexDefinition(Utf8JsonWriter writer, VectorSpacePlan plan, string alias);

    /// <summary>Validates engine-specific metadata and vector field mappings on an existing index.</summary>
    void ValidateEngineMapping(
        VectorSpacePlan plan,
        JsonElement meta,
        JsonElement properties,
        Func<string, InvalidOperationException> wrongShape);

    /// <summary>Writes the engine-specific kNN search request body.</summary>
    void WriteKnnSearchBody(
        Utf8JsonWriter writer,
        VectorSearchRequest request,
        VectorScope scope,
        int candidates,
        int maxSearchCandidates);
}
