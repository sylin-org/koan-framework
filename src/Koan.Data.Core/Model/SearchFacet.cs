using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core.Model;

/// <summary>
/// The data pillar's search view of one Entity (ARCH-0152 M2b): the searchable and lexical declarations folded
/// once from the descriptor's compiled members and declarations.
/// </summary>
public sealed class SearchFacet : IEntityFacet
{
    /// <summary>The search declaration: see <see cref="EntityDescriptor.Search"/>.</summary>
    public SearchableSpec? Search { get; private set; }

    /// <summary>The text members a portable search reads when the Entity declares no search.</summary>
    public IReadOnlyList<SearchableFieldSpec> PortableSearchFields { get; private set; } = [];

    /// <summary>The lexical index an explicit <c>[Searchable]</c> declares, for a store that keeps one.</summary>
    public LexicalSpec? Lexical { get; private set; }

    public void Compile(EntityDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        PortableSearchFields = FoldPortableSearchFields(descriptor);
        Search = FoldSearch(descriptor);
        Lexical = Search is { HasExplicitAttribute: true } explicitSearch
            ? new LexicalSpec(explicitSearch.Properties, explicitSearch.Language)
            : null;
    }

    private SearchableFieldSpec[] FoldPortableSearchFields(EntityDescriptor descriptor)
        => descriptor.DeclaredMembers.Where(member => IsSearchText(descriptor, member))
            .Select(static member => new SearchableFieldSpec(member.Property, 1.0, CaseSensitive: false, Language: null))
            .ToArray();

    private SearchableSpec? FoldSearch(EntityDescriptor descriptor)
    {
        var typeSearch = descriptor.Declaration<SearchableAttribute>();
        var fields = new List<SearchableFieldSpec>();
        string? language = null;
        if (typeSearch is not null)
        {
            if (!string.IsNullOrWhiteSpace(typeSearch.Language))
                language = SearchLanguage(descriptor, null, typeSearch.Language);
            EnsureSearchWeight(descriptor, null, typeSearch.Weight);
            foreach (var member in descriptor.DeclaredMembers)
            {
                if (member.Declared<SearchableAttribute>() is { } own)
                {
                    EnsureSearchable(descriptor, member, own, ref language);
                    fields.Add(new SearchableFieldSpec(member.Property, own.Weight, own.CaseSensitive || typeSearch.CaseSensitive,
                        own.Language ?? typeSearch.Language));
                }
                else if (IsSearchText(descriptor, member))
                {
                    fields.Add(new SearchableFieldSpec(member.Property, typeSearch.Weight, typeSearch.CaseSensitive, typeSearch.Language));
                }
            }

            return fields.Count == 0
                ? null
                : new SearchableSpec(fields.AsReadOnly(), language ?? SearchableSpec.DefaultLanguage, HasExplicitAttribute: true);
        }

        foreach (var member in descriptor.DeclaredMembers)
        {
            if (member.Declared<SearchableAttribute>() is not { } own) continue;
            EnsureSearchable(descriptor, member, own, ref language);
            fields.Add(new SearchableFieldSpec(member.Property, own.Weight, own.CaseSensitive, own.Language));
        }

        if (fields.Count > 0)
            return new SearchableSpec(fields.AsReadOnly(), language ?? SearchableSpec.DefaultLanguage, HasExplicitAttribute: true);

        return (descriptor.Traits & EntityTraitKind.Embedded) != 0 && PortableSearchFields.Count > 0
            ? new SearchableSpec(PortableSearchFields, SearchableSpec.DefaultLanguage, HasExplicitAttribute: false)
            : null;
    }

    // A text member search reads without being named: a persisted string that is not the identity, that may leave to an
    // index (SEC-0045) and that is not left out of embeddings.
    private static bool IsSearchText(EntityDescriptor descriptor, EntityMember member)
        => member.ClrType == typeof(string)
           && member != descriptor.Identity
           && !string.Equals(member.Name, "Id", StringComparison.Ordinal)
           && member.Policy.MayLeave(Egress.Index)
           && !member.Has(EntityMemberFlags.Ignored)
           && !member.Has(EntityMemberFlags.EmbeddingIgnored);

    private static void EnsureSearchable(
        EntityDescriptor descriptor,
        EntityMember member,
        SearchableAttribute declared,
        ref string? language)
    {
        if (member.Has(EntityMemberFlags.Classified))
            throw new InvalidOperationException(
                $"[Searchable] on {descriptor.EntityType.Name}.{member.Name} is not supported because the property is marked [Classified]. " +
                "Classified fields are encrypted at rest and cannot be indexed for plaintext search; remove [Searchable] from the classified property.");
        if (member.Has(EntityMemberFlags.Ignored))
            throw new InvalidOperationException(
                $"[Searchable] on {descriptor.EntityType.Name}.{member.Name} is not supported because the property is marked [IgnoreStorage] or [NotMapped]. " +
                "Unpersisted properties cannot participate in search indexing; remove [Searchable] or persist the property.");
        if (member.ClrType != typeof(string))
            throw new InvalidOperationException(
                $"[Searchable] on {descriptor.EntityType.Name}.{member.Name} requires a string property; {member.ClrType.Name} cannot be tokenized.");

        EnsureSearchWeight(descriptor, member.Name, declared.Weight);
        if (string.IsNullOrWhiteSpace(declared.Language)) return;

        var named = SearchLanguage(descriptor, member.Name, declared.Language);
        if (language is not null && !string.Equals(language, named, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"{descriptor.EntityType.Name} declares two search languages ('{language}' and '{named}'); one entity tokenizes by one language.");
        language = named;
    }

    private static void EnsureSearchWeight(EntityDescriptor descriptor, string? memberName, double weight)
    {
        if (double.IsNaN(weight) || double.IsInfinity(weight) || weight <= 0)
            throw new InvalidOperationException(
                $"[Searchable(Weight = {weight})] on {SearchTarget(descriptor, memberName)} requires a positive finite weight.");
    }

    private static string SearchLanguage(EntityDescriptor descriptor, string? memberName, string raw)
    {
        var named = raw.Trim().ToLowerInvariant();
        if (!LexicalSpec.IsLanguageName(named))
            throw new InvalidOperationException(
                $"[Searchable(Language = \"{raw}\")] on {SearchTarget(descriptor, memberName)} is not a text search " +
                "configuration name: use lower-case letters and underscores, such as \"english\" or \"simple\".");
        return named;
    }

    private static string SearchTarget(EntityDescriptor descriptor, string? memberName) =>
        memberName is null ? descriptor.EntityType.Name : $"{descriptor.EntityType.Name}.{memberName}";
}
