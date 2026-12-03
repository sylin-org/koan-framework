using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Polymorphism;

/// <summary>
/// Polymorphic <see cref="JsonConverterFactory"/> for Entity-family JSON documents.
/// Emits <c>"__koan_type"</c> first on write for every member of a polymorphic family and safely
/// materializes stored variants on read while keeping <see cref="EntityMaterializationScope"/> scoped
/// strictly to the top-level document.
/// </summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class EntityPolymorphicConverterFactory : JsonConverterFactory
{
    private static readonly AsyncLocal<BypassFrame?> CurrentBypass = new();
    private static readonly AsyncLocal<int> NestedReadDepth = new();
    private static readonly AsyncLocal<HashSet<object>?> ActiveWriteCycles = new();

    public static EntityPolymorphicConverterFactory Instance { get; } = new();

    internal static bool IsNestedRead => NestedReadDepth.Value > 0;

    public override bool CanConvert(Type typeToConvert)
    {
        if (TryConsumeBypass(typeToConvert) ||
            !EntityDescriptor.TryFor(typeToConvert, out var descriptor))
        {
            return false;
        }

        return descriptor.IsVariant ||
               EntityTypeCatalog.HasVariants(descriptor.RootType) ||
               EntityMaterializationScope.TargetFor(descriptor.RootType) is not null;
    }

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var converterType = typeof(EntityPolymorphicConverter<>).MakeGenericType(typeToConvert);
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    internal static IDisposable EnterNestedRead()
    {
        var prev = NestedReadDepth.Value;
        NestedReadDepth.Value = prev + 1;
        return new NestedReadLease(prev);
    }

    internal static IDisposable BypassOnce(Type objectType)
    {
        ArgumentNullException.ThrowIfNull(objectType);
        var prior = CurrentBypass.Value;
        var frame = new BypassFrame(objectType);
        CurrentBypass.Value = frame;
        return new BypassLease(frame, prior);
    }

    private static bool TryConsumeBypass(Type objectType)
    {
        var frame = CurrentBypass.Value;
        if (frame is null || frame.Consumed || frame.ObjectType != objectType)
        {
            return false;
        }

        frame.Consumed = true;
        return true;
    }

    private sealed class EntityPolymorphicConverter<T> : JsonConverter<T>
        where T : class
    {
        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;

            var node = JsonNode.Parse(ref reader);
            if (node is null)
                return null;
            if (node is not JsonObject document)
                throw new JsonException($"Expected JSON object for Entity '{typeof(T).FullName}'.");

            var useOperationTarget = !IsNestedRead;
            return (T?)EntityJsonSerialization.MaterializeCore(document, typeof(T), options, useOperationTarget);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            var runtimeType = value.GetType();
            var trackCycles = options.ReferenceHandler is not null;
            HashSet<object>? activeSet = null;
            var addedToSet = false;

            if (trackCycles)
            {
                activeSet = ActiveWriteCycles.Value;
                if (activeSet is null)
                {
                    activeSet = new HashSet<object>(ReferenceEqualityComparer.Instance);
                    ActiveWriteCycles.Value = activeSet;
                }

                if (!activeSet.Add(value))
                {
                    writer.WriteNullValue();
                    return;
                }
                addedToSet = true;
            }

            try
            {
                var bypassOptions = EntityJsonSerialization.GetBypassOptions(options, runtimeType);
                var node = JsonSerializer.SerializeToNode(value, runtimeType, bypassOptions) as JsonObject
                    ?? throw new InvalidDataException(
                        $"Entity JSON serialization produced no object for '{runtimeType.FullName}'.");

                writer.WriteStartObject();
                writer.WriteString(EntityFamilyStorage.TypeField, EntityTypeCatalog.TypeId(runtimeType));
                foreach (var kvp in node)
                {
                    if (string.Equals(kvp.Key, EntityFamilyStorage.TypeField, StringComparison.OrdinalIgnoreCase))
                        continue;

                    writer.WritePropertyName(kvp.Key);
                    if (kvp.Value is null)
                        writer.WriteNullValue();
                    else
                        kvp.Value.WriteTo(writer, options);
                }
                writer.WriteEndObject();
            }
            finally
            {
                if (addedToSet && activeSet is not null)
                {
                    activeSet.Remove(value);
                    if (activeSet.Count == 0)
                        ActiveWriteCycles.Value = null;
                }
            }
        }
    }

    private sealed class NestedReadLease(int previous) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            NestedReadDepth.Value = previous;
        }
    }

    private sealed class BypassFrame(Type objectType)
    {
        public Type ObjectType { get; } = objectType;
        public bool Consumed { get; set; }
    }

    private sealed class BypassLease(BypassFrame frame, BypassFrame? prior) : IDisposable
    {
        private BypassFrame? _frame = frame;

        public void Dispose()
        {
            var current = Interlocked.Exchange(ref _frame, null);
            if (current is null)
            {
                return;
            }

            if (!ReferenceEquals(CurrentBypass.Value, current))
            {
                throw new InvalidOperationException(
                    "Entity JSON converter bypasses must be disposed in reverse order.");
            }

            CurrentBypass.Value = prior;
        }
    }
}
