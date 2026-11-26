using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Core.Commands;
using Koan.Web.Attributes;

namespace Koan.Web.Controllers;

/// <summary>
/// What one action of an <see cref="EntityReadController{TEntity}"/> serves and takes (WEB-0087), compiled once per action and read by
/// every door: whether its controller is <see cref="DeclaredAttribute">declared</see>, the members it writes (<see cref="WritesAttribute"/>),
/// the input it takes beside them (<see cref="InputAttribute{TInput}"/>), the order a declared collection continues through (DATA-0170), and the partitions its controller serves
/// (<see cref="PartitionsAttribute"/>). REST admits a request by it and the route tool's schema is drawn from it, so the two cannot differ.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class EntityOperation
{
    private static readonly ConcurrentDictionary<(MethodInfo? Action, Type Controller), EntityOperation> Compiled = new();

    private EntityOperation(MethodInfo? action, Type controller)
    {
        Declared = IsDeclared(controller);
        Partitions = controller.GetCustomAttribute<PartitionsAttribute>(inherit: true);
        Pagination = action?.GetCustomAttribute<PaginationAttribute>(inherit: true) ?? controller.GetCustomAttribute<PaginationAttribute>(inherit: true);
        var entity = EntityOf(controller);
        if (action is null || entity is null) return;
        _members = entity.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(member => member.GetIndexParameters().Length == 0).ToArray();
        if (action.GetCustomAttribute<WritesAttribute>(inherit: true) is { } writes)
        {
            Writes = writes.Members.Select(name => entity.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) is { CanWrite: true } member
                ? member
                : throw new InvalidOperationException($"[Writes] on {controller.Name}.{action.Name} names '{name}', which is not a writable member of {entity.Name}.")).ToArray();
            WritesRequired = writes.Required.Select(name => Writes.FirstOrDefault(member => member.Name == name)?.Name
                ?? throw new InvalidOperationException($"[Writes] on {controller.Name}.{action.Name} requires '{name}', which it does not write. Name it among its members.")).ToHashSet(StringComparer.Ordinal);
        }
        if (action.GetCustomAttributes(inherit: true).FirstOrDefault(attribute => attribute is IInputAttribute) is IInputAttribute input)
        {
            Input = input.Type;
            InputMembers = input.Type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(member => member.GetIndexParameters().Length == 0).ToArray();
            // An input is what an operation takes beside the entity, so a member of the same name would write the entity past its write set.
            if (InputMembers.FirstOrDefault(member => entity.GetProperty(member.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase) is not null) is { } shared)
                throw new InvalidOperationException($"The input {input.Type.Name} of {controller.Name}.{action.Name} names '{shared.Name}', which is a member of {entity.Name}. An input holds what is not the entity's; name it otherwise, or write the member.");
        }
        if (Declared && action.Name == nameof(EntityReadController<IEntity>.GetCollection) && !IsInherited(action))
        {
            // DATA-0170: a declared collection continues from a sealed key in the order its [Pagination] names, and pages by nothing else.
            if (InputMembers.FirstOrDefault(member => PagingWords.Any(word => Named(member, word))) is { } paging)
                throw new InvalidOperationException($"The input of {controller.Name}.{action.Name} names '{paging.Name}', but a declared collection continues from 'after', a page of 'size' rows, and pages by nothing else. Name it otherwise.");
            try
            {
                Keyset = typeof(Koan.Data.Core.Querying.Keyset<>).MakeGenericType(entity)
                    .GetMethod(nameof(Koan.Data.Core.Querying.Keyset<object>.By), [typeof(string)])!.Invoke(null, [Pagination?.DefaultSort]);
            }
            catch (TargetInvocationException error) when (error.InnerException is { } inner)
            {
                throw new InvalidOperationException($"The order of {controller.Name}.{action.Name}, [Pagination(DefaultSort = \"{Pagination?.DefaultSort}\")], is not one a list can continue through: {inner.Message}", inner);
            }
        }

        if (action.Name == nameof(EntityReadController<IEntity>.GetCollection))
        {
            SupportsView = ControllerSupportsView(controller);
            SupportsWith = ControllerSupportsWith(controller, Declared);
        }
        else if (action.Name == nameof(EntityReadController<IEntity>.GetById))
        {
            SupportsWith = ControllerSupportsWith(controller, Declared);
        }
    }

    /// <summary>The words a declared collection pages by (DATA-0170), which an input of it cannot take.</summary>
    private static readonly string[] PagingWords = [Infrastructure.KoanWebConstants.Query.After, Infrastructure.KoanWebConstants.Query.Size, "page", "pageSize", "all"];

    /// <summary>Whether the controller serves only what it overrides (<see cref="DeclaredAttribute"/>).</summary>
    public bool Declared { get; }

    /// <summary>The members this operation writes, or null where it writes the whole entity.</summary>
    public IReadOnlyList<PropertyInfo>? Writes { get; }

    /// <summary>The names in code of the members among <see cref="Writes"/> the write cannot do without (<see cref="WritesAttribute.Required"/>).</summary>
    public IReadOnlySet<string> WritesRequired { get; } = new HashSet<string>();

    /// <summary>The type of what this operation takes beside the entity's members, or null where it takes nothing else.</summary>
    public Type? Input { get; }

    /// <summary>The members of <see cref="Input"/>, each read from the query or the body under its wire name.</summary>
    public IReadOnlyList<PropertyInfo> InputMembers { get; } = [];

    /// <summary>The order a declared collection continues through (a <c>Keyset&lt;TEntity&gt;</c>, DATA-0170), or null where this operation is
    /// not one.</summary>
    public object? Keyset { get; }

    /// <summary>The <see cref="PaginationAttribute"/> this operation pages by, its action's or else its controller's, or null where neither names
    /// one. <see cref="PaginationPolicy.Of"/> bounds it by the host's safety bounds, so REST clamps a page and the route tool states its bound
    /// from the one policy.</summary>
    public PaginationAttribute? Pagination { get; }

    /// <summary>The partitions the controller serves to a caller who names one, or null where it serves none.</summary>
    public PartitionsAttribute? Partitions { get; }

    /// <summary>Whether this operation supports the <c>view</c> query parameter.</summary>
    public bool SupportsView { get; }

    /// <summary>Whether this operation supports the <c>with</c> relationship expansion query parameter.</summary>
    public bool SupportsWith { get; }

    /// <summary>The compiled operation of <paramref name="action"/> as <paramref name="controller"/> answers it.</summary>
    public static EntityOperation Of(MethodInfo? action, Type controller)
        => Compiled.GetOrAdd((action, controller), static key => new EntityOperation(key.Action, key.Controller));

    /// <summary>Whether <paramref name="controller"/> is a declared entity controller.</summary>
    public static bool IsDeclared(Type controller) => controller.IsDefined(typeof(DeclaredAttribute), inherit: true);

    /// <summary>Whether <paramref name="action"/> is one of the operations defined on the entity controller tiers, overridden or not.</summary>
    public static bool IsEntityOperation(MethodInfo action) => IsEntityTier(action.GetBaseDefinition().DeclaringType);

    /// <summary>Whether <paramref name="action"/> is an operation its controller inherits without overriding it.</summary>
    public static bool IsInherited(MethodInfo action) => IsEntityTier(action.DeclaringType);

    /// <summary>The name a member travels under on the wire.</summary>
    public static string WireName(PropertyInfo member)
        => member.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? char.ToLowerInvariant(member.Name[0]) + member.Name[1..];

    /// <summary>Whether a request may name <paramref name="name"/> in its query, or a body beside the entity: an input member, or the partition
    /// where the controller serves one.</summary>
    internal bool Takes(string name)
        => InputMembers.Any(member => Named(member, name))
           || Keyset is not null && (string.Equals(name, Infrastructure.KoanWebConstants.Query.After, StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(name, Infrastructure.KoanWebConstants.Query.Size, StringComparison.OrdinalIgnoreCase))
           || Partitions is not null && string.Equals(name, Infrastructure.KoanWebConstants.Query.Set, StringComparison.OrdinalIgnoreCase)
           || SupportsView && string.Equals(name, "view", StringComparison.OrdinalIgnoreCase)
           || SupportsWith && string.Equals(name, "with", StringComparison.OrdinalIgnoreCase);

    /// <summary>The member of the entity this operation writes under <paramref name="name"/>, or null.</summary>
    internal PropertyInfo? Written(string name) => Writes?.FirstOrDefault(member => Named(member, name));

    /// <summary>The members of the entity, which a body may name.</summary>
    private readonly PropertyInfo[] _members = [];

    /// <summary>The member a body names under <paramref name="name"/>: its input's, then the entity's; null where it names neither.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PropertyInfo? Member(string name)
        => InputMembers.FirstOrDefault(member => Named(member, name)) ?? _members.FirstOrDefault(member => Named(member, name));

    /// <summary>What a body sent to this operation is refused for where it cannot bind (WEB-0087, WEB-0088): one that is not a JSON object, or
    /// the first value that cannot be the member of the entity or of the input it names, refused naming its field; null where it binds.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Reason? Unfit(JsonNode? body, JsonSerializerOptions options)
    {
        if (body is not JsonObject members) return NotOneObject;
        foreach (var member in members)
            if (Member(member.Key) is { } named && Unfit(member.Key, member.Value, named.PropertyType, options) is { } unfit) return unfit;
        return null;
    }

    /// <summary>What <paramref name="value"/>, sent as <paramref name="name"/>, is refused for where it cannot be <paramref name="type"/>; null where
    /// it can, or where it is no value. The value is read from its JSON representation with strict number handling, so what the body's binding
    /// cannot take (1.5 for a whole number) is refused here too rather than converted.</summary>
    internal static Reason? Unfit(string name, JsonNode? value, Type type, JsonSerializerOptions options)
    {
        if (value is null || value.GetValueKind() == JsonValueKind.Null) return null;
        try
        {
            var json = value.ToJsonString();
            JsonSerializer.Deserialize(json, type, options);
            return null;
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidCastException or ArgumentException or OverflowException or NotSupportedException)
        {
            return CannotTake(name);
        }
    }

    /// <summary>What a value sent as <paramref name="name"/> that cannot be its member is refused with.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Reason CannotTake(string name) => Reason.Invalid(name, $"'{name}' cannot take this value.");

    /// <summary>What a write's body that is not one JSON object is refused with.</summary>
    internal static Reason NotOneObject => Reason.Invalid("A write is one JSON object of the members it writes.");

    internal static bool Named(PropertyInfo member, string name)
        => string.Equals(WireName(member), name, StringComparison.OrdinalIgnoreCase) || string.Equals(member.Name, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>What a request naming <paramref name="name"/>, which this operation does not take, is refused with.</summary>
    internal static Reason NotTaken(string name) => Reason.Invalid(name, $"This address takes no '{name}'.");

    internal static bool IsEntityTier(Type? type)
    {
        if (type is not { IsGenericType: true }) return false;
        var def = type.GetGenericTypeDefinition();
        return def == typeof(EntityReadController<>)
               || def == typeof(EntityWriteController<>)
               || def == typeof(EntityBulkController<>)
               || def == typeof(EntityController<>);
    }

    private static bool IsEntityReadController(Type? type)
        => type is { IsGenericType: true } && type.GetGenericTypeDefinition() == typeof(EntityReadController<>);

    /// <summary>The entity <paramref name="controller"/> serves, or null where it is not a subclass of <see cref="EntityReadController{TEntity}"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Type? EntityOf(Type controller)
    {
        for (var type = controller; type is not null; type = type.BaseType)
            if (IsEntityReadController(type)) return type.GetGenericArguments()[0];
        return null;
    }

    private static bool ControllerSupportsView(Type controller)
    {
        for (var t = controller; t is not null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(EntitySummaryController<,>))
                return true;
        }

        var defaultView = controller.GetProperty("DefaultCollectionView", BindingFlags.Instance | BindingFlags.NonPublic);
        if (defaultView?.GetMethod is { } getter && !IsEntityTier(getter.DeclaringType))
            return true;

        var supportsViews = controller.GetProperty("SupportsViews", BindingFlags.Instance | BindingFlags.NonPublic);
        if (supportsViews?.GetMethod is { } viewsGetter && !IsEntityTier(viewsGetter.DeclaringType))
            return true;

        return false;
    }

    private static bool ControllerSupportsWith(Type controller, bool declared)
    {
        if (!declared) return true;
        var prop = controller.GetProperty("AllowRelationshipExpansion", BindingFlags.Instance | BindingFlags.NonPublic);
        return prop?.GetMethod is { } getter && !IsEntityTier(getter.DeclaringType);
    }
}
