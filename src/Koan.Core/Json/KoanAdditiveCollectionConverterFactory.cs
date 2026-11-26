using System.Collections;
using System.Linq.Expressions;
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

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        if (!TryResolveShape(typeToConvert, out var shape))
            throw new NotSupportedException($"Type '{typeToConvert.FullName}' is not an additive collection.");

        if (shape.AddMethod is not null && shape.ParameterlessCtor is not null)
        {
            var converterType = typeof(AdditiveCollectionConverter<,>).MakeGenericType(typeToConvert, shape.ItemType);
            return (JsonConverter)Activator.CreateInstance(converterType, shape.ParameterlessCtor, shape.AddMethod, shape.ClearMethod)!;
        }

        var ctorConverterType = typeof(EnumerableCtorCollectionConverter<,>).MakeGenericType(typeToConvert, shape.ItemType);
        return (JsonConverter)Activator.CreateInstance(ctorConverterType, shape.EnumerableCtor!)!;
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

        Type? itemType = null;
        foreach (var iface in objectType.GetInterfaces())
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
            }
        }

        if (itemType is null) return false;
        if (typeof(ICollection<>).MakeGenericType(itemType).IsAssignableFrom(objectType))
            return false;

        var parameterlessCtor = objectType.GetConstructor(Type.EmptyTypes);
        var addMethod = objectType.GetMethod("Add", BindingFlags.Instance | BindingFlags.Public, [itemType]);
        if (parameterlessCtor is not null && addMethod is not null)
        {
            var clearMethod = objectType.GetMethod("Clear", BindingFlags.Instance | BindingFlags.Public, Type.EmptyTypes);
            shape = new AdditiveShape(itemType, parameterlessCtor, addMethod, clearMethod, null);
            return true;
        }

        var enumerableType = typeof(IEnumerable<>).MakeGenericType(itemType);
        foreach (var ctor in objectType.GetConstructors(BindingFlags.Instance | BindingFlags.Public))
        {
            var parameters = ctor.GetParameters();
            if (parameters.Length == 1 && parameters[0].ParameterType.IsAssignableFrom(enumerableType))
            {
                shape = new AdditiveShape(itemType, null, null, null, ctor);
                return true;
            }
        }

        return false;
    }

    private readonly record struct AdditiveShape(
        Type ItemType,
        ConstructorInfo? ParameterlessCtor,
        MethodInfo? AddMethod,
        MethodInfo? ClearMethod,
        ConstructorInfo? EnumerableCtor);

    private sealed class AdditiveCollectionConverter<TCollection, TItem> : JsonConverter<TCollection>
        where TCollection : class, IEnumerable<TItem>
    {
        private readonly Func<TCollection> _create;
        private readonly Action<TCollection, TItem> _add;
        private readonly Action<TCollection>? _clear;

        public AdditiveCollectionConverter(ConstructorInfo ctor, MethodInfo add, MethodInfo? clear)
        {
            _create = Expression.Lambda<Func<TCollection>>(Expression.New(ctor)).Compile();

            var target = Expression.Parameter(typeof(TCollection), "collection");
            var item = Expression.Parameter(typeof(TItem), "item");
            _add = Expression.Lambda<Action<TCollection, TItem>>(Expression.Call(target, add, item), target, item).Compile();

            if (clear is not null)
                _clear = Expression.Lambda<Action<TCollection>>(Expression.Call(target, clear), target).Compile();
        }

        public override TCollection? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            if (reader.TokenType != JsonTokenType.StartArray)
                throw new JsonException($"Expected array token when deserializing '{typeof(TCollection).FullName}'.");

            var collection = _create();
            using (var enumerator = collection.GetEnumerator())
            {
                if (enumerator.MoveNext())
                {
                    if (_clear is null)
                    {
                        throw new JsonException(
                            $"Collection '{typeof(TCollection).FullName}' seeds constructor values but has no public Clear(). " +
                            "Use an empty constructor or a JSON constructor that accepts the stored values.");
                    }

                    _clear(collection);
                }
            }

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray)
                    return collection;

                var item = JsonSerializer.Deserialize<TItem>(ref reader, options)!;
                _add(collection, item);
            }

            throw new JsonException($"Unexpected end of JSON when reading '{typeof(TCollection).FullName}'.");
        }

        public override void Write(Utf8JsonWriter writer, TCollection value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var item in value)
            {
                JsonSerializer.Serialize(writer, item, options);
            }
            writer.WriteEndArray();
        }
    }

    private sealed class EnumerableCtorCollectionConverter<TCollection, TItem> : JsonConverter<TCollection>
        where TCollection : class, IEnumerable<TItem>
    {
        private readonly Func<IEnumerable<TItem>, TCollection> _create;

        public EnumerableCtorCollectionConverter(ConstructorInfo ctor)
        {
            var param = Expression.Parameter(typeof(IEnumerable<TItem>), "items");
            var argType = ctor.GetParameters()[0].ParameterType;
            var converted = argType == typeof(IEnumerable<TItem>)
                ? (Expression)param
                : Expression.Convert(param, argType);
            _create = Expression.Lambda<Func<IEnumerable<TItem>, TCollection>>(Expression.New(ctor, converted), param).Compile();
        }

        public override TCollection? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            if (reader.TokenType != JsonTokenType.StartArray)
                throw new JsonException($"Expected array token when deserializing '{typeof(TCollection).FullName}'.");

            var items = new List<TItem>();
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray)
                    return _create(items);

                items.Add(JsonSerializer.Deserialize<TItem>(ref reader, options)!);
            }

            throw new JsonException($"Unexpected end of JSON when reading '{typeof(TCollection).FullName}'.");
        }

        public override void Write(Utf8JsonWriter writer, TCollection value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var item in value)
            {
                JsonSerializer.Serialize(writer, item, options);
            }
            writer.WriteEndArray();
        }
    }
}
