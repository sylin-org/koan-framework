using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Koan.Core.Json;

/// <summary>
/// Restores concrete additive domain collections implementing <see cref="IEnumerable{T}"/> (excluding
/// <see cref="string"/>, <see cref="IList"/>, <see cref="ICollection{T}"/>, and <see cref="IDictionary"/>)
/// that expose either a public parameterless constructor + <c>Add(T)</c> (requiring public <c>Clear()</c> if
/// constructor-seeded) or a single-parameter <c>IEnumerable&lt;T&gt;</c> constructor.
/// </summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class KoanAdditiveCollectionConverterFactory : JsonConverterFactory
{
    public static KoanAdditiveCollectionConverterFactory Instance { get; } = new();

    public override bool CanConvert(Type typeToConvert) => TryResolveShape(typeToConvert, out _);

    // ARCH-0150: the converters are non-generic JsonConverter<object> instances that System.Text.Json casts to the
    // collection type, so no generic type closes over a value-type element at runtime (NativeAOT-safe).
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        if (!TryResolveShape(typeToConvert, out var shape))
            throw new NotSupportedException($"Type '{typeToConvert.FullName}' is not an additive collection.");

        if (shape.AddMethod is not null && shape.ParameterlessCtor is not null)
            return new AdditiveCollectionConverter(typeToConvert, shape.ItemType, shape.ParameterlessCtor, shape.AddMethod, shape.ClearMethod);

        return new EnumerableCtorCollectionConverter(typeToConvert, shape.ItemType, shape.EnumerableInterface, shape.EnumerableCtor!);
    }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static bool TryGetElementType(Type typeToConvert, out Type itemType)
    {
        if (TryResolveShape(typeToConvert, out var shape))
        {
            itemType = shape.ItemType;
            return true;
        }

        itemType = null!;
        return false;
    }

    private static bool TryResolveShape(Type objectType, out AdditiveShape shape)
    {
        shape = default;
        if (objectType == typeof(string) ||
            objectType.IsArray ||
            objectType.IsAbstract ||
            objectType.IsInterface ||
            typeof(IList).IsAssignableFrom(objectType) ||
            typeof(IDictionary).IsAssignableFrom(objectType))
        {
            return false;
        }

        var ns = objectType.Namespace;
        if (ns is not null && (ns.StartsWith("System.Collections", StringComparison.Ordinal) ||
                               ns.StartsWith("System.Text.Json", StringComparison.Ordinal)))
        {
            return false;
        }

        // Interfaces are read from the type itself rather than constructed with MakeGenericType, so a
        // value-type element never requires a runtime generic instantiation.
        Type? itemType = null;
        Type? enumerableInterface = null;
        var interfaces = objectType.GetInterfaces();
        foreach (var iface in interfaces)
        {
            if (!iface.IsGenericType) continue;
            var def = iface.GetGenericTypeDefinition();
            if (def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>))
                return false;
            if (def == typeof(IEnumerable<>))
            {
                var candidate = iface.GetGenericArguments()[0];
                if (itemType is not null && itemType != candidate)
                    return false;
                itemType = candidate;
                enumerableInterface = iface;
            }
        }

        if (itemType is null || enumerableInterface is null) return false;
        foreach (var iface in interfaces)
        {
            if (iface.IsGenericType
                && iface.GetGenericTypeDefinition() == typeof(ICollection<>)
                && iface.GetGenericArguments()[0] == itemType)
            {
                return false;
            }
        }

        var parameterlessCtor = objectType.GetConstructor(Type.EmptyTypes);
        var addMethod = objectType.GetMethod("Add", BindingFlags.Instance | BindingFlags.Public, [itemType]);
        if (parameterlessCtor is not null && addMethod is not null)
        {
            var clearMethod = objectType.GetMethod("Clear", BindingFlags.Instance | BindingFlags.Public, Type.EmptyTypes);
            shape = new AdditiveShape(itemType, enumerableInterface, parameterlessCtor, addMethod, clearMethod, null);
            return true;
        }

        foreach (var ctor in objectType.GetConstructors(BindingFlags.Instance | BindingFlags.Public))
        {
            var parameters = ctor.GetParameters();
            if (parameters.Length == 1 && AcceptsEnumerableOf(parameters[0].ParameterType, enumerableInterface, itemType))
            {
                shape = new AdditiveShape(itemType, enumerableInterface, null, null, null, ctor);
                return true;
            }
        }

        return false;
    }

    // Equivalent to parameterType.IsAssignableFrom(typeof(IEnumerable<TItem>)) without constructing that type:
    // IEnumerable<TItem> is assignable to itself, its non-generic base, object, and (reference elements only)
    // a covariant IEnumerable<TBase>.
    private static bool AcceptsEnumerableOf(Type parameterType, Type enumerableInterface, Type itemType)
    {
        if (parameterType == enumerableInterface || parameterType == typeof(IEnumerable) || parameterType == typeof(object))
            return true;

        return !itemType.IsValueType
               && parameterType.IsGenericType
               && parameterType.GetGenericTypeDefinition() == typeof(IEnumerable<>)
               && parameterType.GetGenericArguments()[0].IsAssignableFrom(itemType);
    }

    private readonly record struct AdditiveShape(
        Type ItemType,
        Type EnumerableInterface,
        ConstructorInfo? ParameterlessCtor,
        MethodInfo? AddMethod,
        MethodInfo? ClearMethod,
        ConstructorInfo? EnumerableCtor);

    private sealed class AdditiveCollectionConverter : JsonConverter<object>
    {
        private readonly Type _collectionType;
        private readonly Type _itemType;
        private readonly ConstructorInvoker _create;
        private readonly MethodInvoker _add;
        private readonly MethodInvoker? _clear;

        public AdditiveCollectionConverter(Type collectionType, Type itemType, ConstructorInfo ctor, MethodInfo add, MethodInfo? clear)
        {
            _collectionType = collectionType;
            _itemType = itemType;
            _create = ConstructorInvoker.Create(ctor);
            _add = MethodInvoker.Create(add);
            _clear = clear is null ? null : MethodInvoker.Create(clear);
        }

        public override bool CanConvert(Type typeToConvert) => typeToConvert == _collectionType;

        public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            if (reader.TokenType != JsonTokenType.StartArray)
                throw new JsonException($"Expected array token when deserializing '{_collectionType.FullName}'.");

            var collection = _create.Invoke();
            if (HasAny((IEnumerable)collection))
            {
                if (_clear is null)
                {
                    throw new JsonException(
                        $"Collection '{_collectionType.FullName}' seeds constructor values but has no public Clear(). " +
                        "Use an empty constructor or a JSON constructor that accepts the stored values.");
                }

                _clear.Invoke(collection);
            }

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray)
                    return collection;

                var item = JsonSerializer.Deserialize(ref reader, _itemType, options);
                _add.Invoke(collection, item);
            }

            throw new JsonException($"Unexpected end of JSON when reading '{_collectionType.FullName}'.");
        }

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
            => WriteItems(writer, (IEnumerable)value, _itemType, options);

        private static bool HasAny(IEnumerable collection)
        {
            var enumerator = collection.GetEnumerator();
            try
            {
                return enumerator.MoveNext();
            }
            finally
            {
                (enumerator as IDisposable)?.Dispose();
            }
        }
    }

    private sealed class EnumerableCtorCollectionConverter : JsonConverter<object>
    {
        private readonly Type _collectionType;
        private readonly Type _itemType;
        private readonly Type _enumerableInterface;
        private readonly ConstructorInvoker _create;

        public EnumerableCtorCollectionConverter(Type collectionType, Type itemType, Type enumerableInterface, ConstructorInfo ctor)
        {
            _collectionType = collectionType;
            _itemType = itemType;
            _enumerableInterface = enumerableInterface;
            _create = ConstructorInvoker.Create(ctor);
        }

        public override bool CanConvert(Type typeToConvert) => typeToConvert == _collectionType;

        public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            if (reader.TokenType != JsonTokenType.StartArray)
                throw new JsonException($"Expected array token when deserializing '{_collectionType.FullName}'.");

            // The element type's own IEnumerable<T> contract materializes the stored values; System.Text.Json owns
            // that list instantiation, and every element is read with the same element contract as before.
            var items = JsonSerializer.Deserialize(ref reader, _enumerableInterface, options)
                ?? throw new JsonException($"Unexpected end of JSON when reading '{_collectionType.FullName}'.");
            return _create.Invoke(items);
        }

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
            => WriteItems(writer, (IEnumerable)value, _itemType, options);
    }

    private static void WriteItems(Utf8JsonWriter writer, IEnumerable value, Type itemType, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value)
        {
            JsonSerializer.Serialize(writer, item, itemType, options);
        }
        writer.WriteEndArray();
    }
}
