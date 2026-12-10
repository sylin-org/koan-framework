using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Pipeline;

namespace Koan.Data.Core;

/// <summary>
/// The form a framework message carries a value in (SEC-0045 §4): Transport, Events, the outbox, job payloads and step
/// checkpoints. An Entity is serialized through the same field transform as storage, so a member encrypted at rest
/// travels as its ciphertext and a receiver that shares the key provider reads it back with
/// <see cref="Deserialize{T}(string, IServiceProvider?)"/>. A member that may not leave in a message and is not carried
/// in a stored form (a write-only one, or any classified member of a value no transform covers) is omitted.
/// <c>entity.ToJson()</c> keeps its meaning for application code; the framework's message paths use this instead.
/// </summary>
public static class EntityMessageForm
{
    // For an Entity whose transform already holds its encrypted members as ciphertext: only a member with no stored form
    // to carry is left out.
    private static readonly JsonSerializerOptions Transformed = Create(static policy =>
        !policy.MayLeave(Egress.Message) && !policy.EncryptAtRest);

    // For any other value: every member that may not leave in a message is left out.
    private static readonly JsonSerializerOptions Plain = Create(static policy => !policy.MayLeave(Egress.Message));

    /// <summary>The message form of <paramref name="value"/> in <paramref name="services"/>' host.</summary>
    public static string Serialize(object? value, IServiceProvider? services)
    {
        if (value is null) return JsonSerializer.Serialize<object?>(null, JsonDefaults.Options);
        if (value is IEntity && Plan(services)?.For(value.GetType()) is { HasTransforms: true } plan)
            return JsonSerializer.Serialize<object?>(plan.CloneForWrite(value), Transformed);
        return JsonSerializer.Serialize<object?>(value, Plain);
    }

    /// <summary>Reads a message form back: an Entity's encrypted members are restored through the host's transform.</summary>
    public static T? Deserialize<T>(string json, IServiceProvider? services)
    {
        ArgumentNullException.ThrowIfNull(json);
        var value = json.FromJson<T>();
        Restore(value, services);
        return value;
    }

    /// <summary>Reads a message form back as <paramref name="type"/>.</summary>
    public static object? Deserialize(string json, Type type, IServiceProvider? services)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(type);
        var value = json.FromJson(type);
        Restore(value, services);
        return value;
    }

    private static void Restore(object? value, IServiceProvider? services)
    {
        if (value is IEntity && Plan(services)?.For(value.GetType()) is { HasTransforms: true } plan)
            plan.ApplyOnRead(value);
    }

    private static StorageFieldTransformPlan? Plan(IServiceProvider? services)
        => (services ?? Koan.Core.Hosting.App.AppHost.Current)?.GetService(typeof(StorageFieldTransformPlan)) as StorageFieldTransformPlan;

    private static JsonSerializerOptions Create(Func<FieldPolicy, bool> omit)
    {
        var options = KoanJson.CreateWireOptions();
        var resolver = (DefaultJsonTypeInfoResolver)options.TypeInfoResolver!;
        resolver.Modifiers.Add(typeInfo =>
        {
            if (typeInfo.Kind != JsonTypeInfoKind.Object) return;
            foreach (var property in typeInfo.Properties)
            {
                if (property.IsExtensionData || property.AttributeProvider is not MemberInfo member) continue;
                if (omit(FieldPolicy.Resolve(member))) property.ShouldSerialize = static (_, _) => false;
            }
        });
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
