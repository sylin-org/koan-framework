using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Koan.AI.Contracts.Options;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Media;
using Koan.Storage.Abstractions;
using Koan.Storage.Extensions;

namespace Koan.AI;

public static class EntityUnderstandingExtensions
{
    internal static readonly JsonSerializerOptions ScrubbedWireOptions = CreateScrubbedWireOptions();

    public static EntityGraphAiContext<TEntity> WithRelatives<TEntity>(this TEntity entity)
        where TEntity : class, IEntity<string>
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new EntityGraphAiContext<TEntity>(entity);
    }

    public static Task<T> Understand<T>(
        this IEntity entity,
        string? instruction = null,
        ChatOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var scrubbedJson = SerializeScrubbed(entity);
        return Ai.Understand<T>(scrubbedJson, instruction, options, ct);
    }

    public static async Task<T> Understand<T>(
        this MediaEntity media,
        string? instruction = null,
        ChatOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(media);
        var bytes = await media.ReadAllBytes(ct).ConfigureAwait(false);
        var mimeType = string.IsNullOrWhiteSpace(media.ContentType) ? "image/jpeg" : media.ContentType;
        return await Ai.Understand<T>(bytes, mimeType, instruction, options, ct).ConfigureAwait(false);
    }

    public static async Task<AiAttachment> ToAttachment(
        this MediaEntity media,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(media);
        var bytes = await media.ReadAllBytes(ct).ConfigureAwait(false);
        var mimeType = !string.IsNullOrWhiteSpace(media.ContentType)
            ? media.ContentType!
            : !string.IsNullOrWhiteSpace(media.Name)
                ? AiAttachment.InferMimeType(media.Name)
                : "application/octet-stream";
        return AiAttachment.FromBytes(bytes, mimeType, media.Name);
    }

    public static async Task<AiAttachment> ToAttachment(
        this IStorageObject storageObject,
        string? mimeType = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(storageObject);
        var bytes = await storageObject.ReadAllBytes(ct).ConfigureAwait(false);
        var effectiveMime = !string.IsNullOrWhiteSpace(mimeType)
            ? mimeType.Trim()
            : !string.IsNullOrWhiteSpace(storageObject.ContentType)
                ? storageObject.ContentType!
                : !string.IsNullOrWhiteSpace(storageObject.Name)
                    ? AiAttachment.InferMimeType(storageObject.Name)
                    : "application/octet-stream";
        return AiAttachment.FromBytes(bytes, effectiveMime, storageObject.Name);
    }

    public static Task<TMedia> SaveTo<TMedia>(
        this AiMediaArtifact artifact,
        string? name = null,
        CancellationToken ct = default)
        where TMedia : MediaEntity, new()
    {
        ArgumentNullException.ThrowIfNull(artifact);

        if (!string.IsNullOrWhiteSpace(name))
        {
            using var stream = new MemoryStream(artifact.Data);
            return MediaEntityExtensions.Upload<TMedia>(stream, name, artifact.ContentType, ct: ct);
        }

        return MediaEntityExtensions.Store<TMedia>(artifact.Data, artifact.FileName, artifact.ContentType, ct: ct);
    }

    public static async Task<TMedia> SaveTo<TMedia>(
        this Task<AiMediaArtifact> artifactTask,
        string? name = null,
        CancellationToken ct = default)
        where TMedia : MediaEntity, new()
    {
        ArgumentNullException.ThrowIfNull(artifactTask);
        var artifact = await artifactTask.ConfigureAwait(false);
        return await artifact.SaveTo<TMedia>(name, ct).ConfigureAwait(false);
    }

    public static async Task<TMedia> SaveTo<TMedia>(
        this AiMediaArtifact artifact,
        TMedia target,
        CancellationToken ct = default)
        where TMedia : MediaEntity, new()
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(target);

        var logicalKey = string.IsNullOrWhiteSpace(target.Key)
            ? (!string.IsNullOrWhiteSpace(target.Name) ? target.Name : artifact.FileName)
            : target.Key;

        using var stream = new MemoryStream(artifact.Data);
        var hydrated = await MediaEntityExtensions.Onboard<TMedia>(logicalKey, stream, artifact.ContentType, ct).ConfigureAwait(false);

        target.Key = hydrated.Key;
        if (string.IsNullOrWhiteSpace(target.Name))
        {
            target.Name = hydrated.Name;
        }
        target.ContentType = hydrated.ContentType;
        target.Size = hydrated.Size;
        target.ContentHash = hydrated.ContentHash;
        target.CreatedAt = hydrated.CreatedAt;
        target.UpdatedAt = hydrated.UpdatedAt;
        target.Provider = hydrated.Provider;
        target.Container = hydrated.Container;
        if (target.Tags is null && hydrated.Tags is not null)
        {
            target.Tags = hydrated.Tags;
        }

        await target.Save(ct).ConfigureAwait(false);
        return target;
    }

    public static async Task<TMedia> SaveTo<TMedia>(
        this Task<AiMediaArtifact> artifactTask,
        TMedia target,
        CancellationToken ct = default)
        where TMedia : MediaEntity, new()
    {
        ArgumentNullException.ThrowIfNull(artifactTask);
        ArgumentNullException.ThrowIfNull(target);
        var artifact = await artifactTask.ConfigureAwait(false);
        return await artifact.SaveTo(target, ct).ConfigureAwait(false);
    }

    internal static string SerializeScrubbed(IEntity entity)
        => JsonSerializer.Serialize(entity, entity.GetType(), ScrubbedWireOptions);

    internal static string SerializeScrubbedObject(object entity)
        => JsonSerializer.Serialize(entity, entity.GetType(), ScrubbedWireOptions);

    private static JsonSerializerOptions CreateScrubbedWireOptions()
    {
        var options = KoanJson.CreateWireOptions();
        var resolver = (DefaultJsonTypeInfoResolver)options.TypeInfoResolver!;
        resolver.Modifiers.Add(static typeInfo =>
        {
            if (typeInfo.Kind != JsonTypeInfoKind.Object)
            {
                return;
            }

            foreach (var prop in typeInfo.Properties)
            {
                if (prop.IsExtensionData)
                {
                    continue;
                }

                if (prop.AttributeProvider is MemberInfo member && IsExcludedFromAi(member, typeInfo.Type))
                {
                    prop.ShouldSerialize = static (_, _) => false;
                }
            }
        });
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private static bool IsExcludedFromAi(MemberInfo member, Type? ownerType)
    {
        if (member.IsDefined(typeof(IgnoreStorageAttribute), inherit: true)
            || member.IsDefined(typeof(NotMappedAttribute), inherit: true))
        {
            return true;
        }

        var policy = FieldPolicy.Resolve(member);
        if (policy.MayLeave(Egress.Agent))
        {
            return false;
        }

        if (policy.IsNeverForAi)
        {
            return true;
        }

        var allowed = member.IsDefined(typeof(AllowClassifiedAiAttribute), inherit: true)
            || (ownerType ?? member.DeclaringType)?.IsDefined(typeof(AllowClassifiedAiAttribute), inherit: true) == true;
        return !allowed;
    }
}
