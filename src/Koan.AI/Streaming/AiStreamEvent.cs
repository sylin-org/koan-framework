using System.Text.Json.Serialization.Metadata;
using System.Text.Json;
using Koan.AI.Resilience;
using Koan.Core.Failures;

namespace Koan.AI.Streaming;

/// <summary>
/// One event of a streamed answer as <see cref="AiStreamReader"/> framed it: the event's name, when the framing names
/// events, and its data.
/// </summary>
/// <param name="Name">The server-sent <c>event:</c> field, or null.</param>
/// <param name="Data">The event's data: the joined <c>data:</c> lines, or one JSON line.</param>
public readonly record struct AiStreamEvent(string? Name, string Data)
{
    /// <summary>
    /// Reads the data as <typeparamref name="T"/>. Data that is not that JSON fails the stream here, as core's
    /// <see cref="AdapterFailureKind.InvalidResponse"/> naming the node: a malformed line is never skipped.
    /// </summary>
    /// <param name="provider">The provider id the failure names.</param>
    /// <param name="options">The adapter's wire options.</param>
    public T Read<T>(string provider, JsonSerializerOptions options)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(Data, options) ?? throw Malformed(provider, null);
        }
        catch (JsonException ex)
        {
            throw Malformed(provider, ex);
        }
    }

    /// <summary>Reads the data as <typeparamref name="T"/> through the adapter's source-generated wire context; data that
    /// is not that JSON fails the stream here, as <see cref="Read{T}(string, JsonSerializerOptions)"/> does.</summary>
    /// <param name="provider">The provider id the failure names.</param>
    /// <param name="type">The event type's information from the adapter's <c>JsonSerializerContext</c>.</param>
    public T Read<T>(string provider, JsonTypeInfo<T> type)
    {
        try
        {
            return JsonSerializer.Deserialize(Data, type) ?? throw Malformed(provider, null);
        }
        catch (JsonException ex)
        {
            throw Malformed(provider, ex);
        }
    }

    private static AdapterFailureException Malformed(string provider, Exception? inner)
        => new(
            AdapterFailureKind.InvalidResponse,
            nativeCode: null,
            retrySafe: false,
            $"AI provider '{provider}' sent a stream event that is not readable{(inner is JsonException json && json.Path is { } path ? $" (at {path})" : "")}. " +
            "The stream stops here; chunks already received stand.",
            innerException: inner,
            nodeId: AiFailure.NodeIdOf(provider));
}
