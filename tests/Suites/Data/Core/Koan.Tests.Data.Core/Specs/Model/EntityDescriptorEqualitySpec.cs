using System.Reflection;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Optimization;
using Koan.Data.Vector.Model;
using Koan.Tests.Data.Core.EntityFamilyFixtures;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Model;

/// <summary>
/// The generated member table is the NativeAOT path; the reflective build covers types the generator never saw.
/// Both must produce the same descriptor (data 2, D1).
/// </summary>
public sealed class EntityDescriptorEqualitySpec
{
    public static TheoryData<Type> FixtureEntities() =>
    [
        typeof(ImportedFamilyMedia),
        typeof(DescriptorFolder),
        typeof(DescriptorNote),
        typeof(DescriptorKeyed),
        typeof(DescriptorCircle),
        typeof(DescriptorPrivateIdentity),
        typeof(DescriptorInitIdentity),
        typeof(DescriptorBothAdapters),
        typeof(DescriptorBlankAdapter),
        typeof(DescriptorPolicy),
        typeof(DescriptorStamped),
        typeof(DescriptorTypeTtl),
        typeof(DescriptorDeclared),
        typeof(DescriptorSearchTyped),
        typeof(DescriptorEmbedded),
        typeof(DescriptorExplicitEmbedding),
        typeof(DescriptorStoredChild),
    ];

    [Theory]
    [MemberData(nameof(FixtureEntities))]
    public void Generated_and_reflective_builds_produce_the_same_descriptor(Type entityType)
    {
        RuntimeHelpers.RunModuleConstructor(entityType.Module.ModuleHandle);
        EntityDescriptor.BuildCatalog().Descriptors.Select(static d => d.EntityType).Should().Contain(entityType,
            "the fixture assembly's generated module initializer declares the Entity");

        var generated = EntityDescriptor.For(entityType);
        var reflected = EntityDescriptor.Reflect(entityType);

        reflected.EntityType.Should().Be(generated.EntityType);
        reflected.KeyType.Should().Be(generated.KeyType);
        reflected.RootType.Should().Be(generated.RootType);
        reflected.VariantType.Should().Be(generated.VariantType);
        reflected.DataSource.Should().Be(generated.DataSource);
        reflected.Adapter.Should().Be(generated.Adapter);
        reflected.Facet<VectorFacet>().Adapter.Should().Be(generated.Facet<VectorFacet>().Adapter);
        reflected.Storage.Should().Be(generated.Storage);
        reflected.Policy.Should().Be(generated.Policy);
        reflected.StorageOptimization.Should().BeEquivalentTo(generated.StorageOptimization);
        reflected.Traits.Should().Be(generated.Traits);
        reflected.HasRenamedMembers.Should().Be(generated.HasRenamedMembers);
        reflected.Identity.Name.Should().Be(generated.Identity.Name);
        reflected.Version?.Name.Should().Be(generated.Version?.Name);
        reflected.Ttl?.Name.Should().Be(generated.Ttl?.Name);
        reflected.TtlDefault.Should().Be(generated.TtlDefault);
        reflected.Parents.Select(static p => p.Name).Should().Equal(generated.Parents.Select(static p => p.Name));

        reflected.Members.Select(Describe).Should().Equal(generated.Members.Select(Describe));
        reflected.Declarations.Select(DescribeDeclaration).Should().Equal(generated.Declarations.Select(DescribeDeclaration));
        for (var i = 0; i < generated.Members.Count; i++)
        {
            reflected.Members[i].Declarations.Select(DescribeDeclaration).Should().Equal(
                generated.Members[i].Declarations.Select(DescribeDeclaration),
                $"'{generated.Members[i].Name}' carries the same declarations through either build");
        }

        reflected.Indexes.Select(DescribeIndex).Should().Equal(generated.Indexes.Select(DescribeIndex));
        reflected.Projection.Select(DescribeProjected).Should().Equal(generated.Projection.Select(DescribeProjected));
        reflected.ValidationPlan.HasValidation.Should().Be(generated.ValidationPlan.HasValidation);
        DescribeSearch(reflected.Search).Should().Be(DescribeSearch(generated.Search));
        reflected.PortableSearchFields.Select(DescribeSearchField).Should().Equal(generated.PortableSearchFields.Select(DescribeSearchField));
        (reflected.Lexical is null ? "none" : $"{reflected.Lexical.Language}:{string.Join(',', reflected.Lexical.Fields)}")
            .Should().Be(generated.Lexical is null ? "none" : $"{generated.Lexical.Language}:{string.Join(',', generated.Lexical.Fields)}");

        var written = Activator.CreateInstance(entityType)!;
        var readBack = Activator.CreateInstance(entityType)!;
        for (var i = 0; i < generated.Members.Count; i++)
        {
            var member = generated.Members[i];
            if (!member.CanWrite) continue;
            var value = Sample(member.ClrType);
            member.Set(written, value);
            reflected.Members[i].Set(readBack, value);
        }

        for (var i = 0; i < generated.Members.Count; i++)
        {
            generated.Members[i].Get(readBack).Should().Be(reflected.Members[i].Get(written),
                $"'{generated.Members[i].Name}' reads the same value through either build");
        }
    }

    [Fact]
    public void The_member_table_follows_the_declared_rules()
    {
        RuntimeHelpers.RunModuleConstructor(typeof(DescriptorNote).Module.ModuleHandle);
        var note = EntityDescriptor.For<DescriptorNote>();

        note.Member("Item").Should().BeNull("indexers are not members");
        note.RequireMember(nameof(DescriptorNote.Computed)).Has(EntityMemberFlags.Ignored).Should().BeTrue();
        note.RequireMember(nameof(DescriptorNote.Scratch)).Has(EntityMemberFlags.Ignored).Should().BeTrue();
        note.RequireMember(nameof(DescriptorNote.Stamp)).CanWrite.Should().BeTrue("the member table reaches an init-only setter");
        note.RequireMember(nameof(DescriptorNote.PrivateSetter)).CanWrite.Should().BeTrue("the member table reaches a private setter");
        note.RequireMember(nameof(DescriptorNote.ReadOnlyLabel)).CanWrite.Should().BeFalse("a get-only member stays read-only");
        note.RequireMember(nameof(DescriptorNote.Title)).JsonName.Should().Be("note_title");
        note.RequireMember(nameof(DescriptorNote.Title)).PriorNames.Should().Equal("Heading", "Caption");
        note.RequireMember(nameof(DescriptorNote.Text)).JsonName.Should().Be("text");
        note.RequireMember(nameof(DescriptorNote.Email)).Has(EntityMemberFlags.Classified).Should().BeTrue();
        note.RequireMember(nameof(DescriptorNote.Risk)).Has(EntityMemberFlags.Privileged).Should().BeTrue();
        note.RequireMember(nameof(DescriptorNote.ExpiresAt)).Has(EntityMemberFlags.Ttl).Should().BeTrue();
        note.Version!.Name.Should().Be(nameof(DescriptorNote.Revision));
        note.Parents.Select(static p => (p.Name, p.Parent, p.OnDelete)).Should().Equal(
            (nameof(DescriptorNote.ArchiveFolderId), typeof(DescriptorFolder), Koan.Data.Abstractions.Annotations.DeleteBehavior.SetNull),
            (nameof(DescriptorNote.FolderId), typeof(DescriptorFolder), Koan.Data.Abstractions.Annotations.DeleteBehavior.Cascade));
        note.Members.Select(static m => m.Name).Should().BeInAscendingOrder(StringComparer.Ordinal);

        var keyed = EntityDescriptor.For<DescriptorKeyed>();
        keyed.Identity.Name.Should().Be(nameof(DescriptorKeyed.Code));
        keyed.Version!.Name.Should().Be(nameof(DescriptorKeyed.ETag));

        var circle = EntityDescriptor.For<DescriptorCircle>();
        circle.RequireMember(nameof(DescriptorCircle.Summary)).Has(EntityMemberFlags.Searchable).Should()
            .BeTrue("attributes on an overridden property still describe the member");
        circle.Identity.Property.Should().BeSameAs(typeof(DescriptorCircle).GetProperty("Id"),
            "a member's property is the one the Entity type reflects, found once");
        circle.StorageOptimization.OptimizationType.Should().Be(StorageOptimizationType.Guid, "an Entity stores its string identity as a GUID");

        var both = EntityDescriptor.For<DescriptorBothAdapters>();
        both.Adapter.Should().Be("sqlite", "[SourceAdapter] comes before [DataAdapter]");
        both.DataSource.Should().Be("fixtures");
        var blank = EntityDescriptor.For<DescriptorBlankAdapter>();
        blank.Adapter.Should().Be("memory", "a blank [SourceAdapter] name is none");
        blank.DataSource.Should().BeNull("a blank [DataSource] name is none");

        var policy = EntityDescriptor.For<DescriptorPolicy>();
        policy.Policy.Should().Be(new EntityPolicy(Koan.Data.Abstractions.Annotations.StorageLayout.Columns, ReadOnly: true,
            IgnoreAmbientPartition: true, IsFramework: true, StorageOptimizationType.None, "kept as text"));
        policy.StorageOptimization.OptimizationType.Should().Be(StorageOptimizationType.None);
        policy.StorageOptimization.Reason.Should().Be("kept as text");
        EntityDescriptor.For<DescriptorFolder>().Policy.Should().Be(EntityPolicy.Default, "a [Storage] name declares no policy");
        var stored = EntityDescriptor.For<DescriptorStoredChild>();
        stored.Storage!.Name.Should().Be("stored_rows", "the base type's [Storage] names the child's storage");
        stored.Policy.Should().Be(EntityPolicy.Default, "a base type's [Storage] declares no policy for its child (rule 1)");
        stored.Traits.Should().Be(Koan.Data.Abstractions.Annotations.EntityTraitKind.Audited,
            "a custom IEntityTraitAttribute is a declaration the descriptor folds");

        var stamped = EntityDescriptor.For<DescriptorStamped>();
        stamped.RequireMember(nameof(DescriptorStamped.Handle)).Flags.Should()
            .HaveFlag(EntityMemberFlags.Trim).And.HaveFlag(EntityMemberFlags.Lowercase);
        stamped.RequireMember(nameof(DescriptorStamped.Code)).Has(EntityMemberFlags.Uppercase).Should().BeTrue();
        stamped.RequireMember(nameof(DescriptorStamped.Sealed)).CanWrite.Should().BeTrue("hygiene stamps a private setter too");
        stamped.RequireMember(nameof(DescriptorStamped.CreatedAt)).Has(EntityMemberFlags.Timestamp).Should().BeTrue();
        stamped.RequireMember(nameof(DescriptorStamped.UpdatedAt)).Has(EntityMemberFlags.TimestampOnSave).Should().BeTrue();
        stamped.RequireMember(nameof(DescriptorStamped.UpdatedAt)).Has(EntityMemberFlags.Timestamp).Should().BeFalse();
        stamped.Ttl!.Name.Should().Be(nameof(DescriptorStamped.ExpiresAt));
        stamped.TtlDefault.Should().Be(TimeSpan.FromMinutes(30), "the member's [ExpiresAfter] comes before the type's");
        EntityDescriptor.For<DescriptorTypeTtl>().TtlDefault.Should().Be(TimeSpan.FromSeconds(90));
        note.TtlDefault.Should().BeNull("a [Ttl] without [ExpiresAfter] has no default");
        policy.Ttl.Should().BeNull();

        var declared = EntityDescriptor.For<DescriptorDeclared>();
        declared.Storage!.Name.Should().Be("declared_rows", "the type's [StorageName] names its storage");
        declared.RequireMember(nameof(DescriptorDeclared.Code)).ColumnName.Should().Be("code_col", "[Column] names the column");
        declared.RequireMember(nameof(DescriptorDeclared.Label)).ColumnName.Should().Be("label_col", "a member's [StorageName] names it");
        declared.RequireMember(nameof(DescriptorDeclared.ExpiresAt)).Has(EntityMemberFlags.Ttl).Should().BeTrue("[Ttl] is folded into the flag");
        declared.Indexes.Select(DescribeIndex).Should().Equal(
            ":True:True:False:False:Id",
            "ix_rank:False:False:False:False:Rank",
            ":False:False:False:False:First,Second",
            ":True:False:False:False:Code",
            "ix_expiry:False:False:True:True:ExpiresAt",
            "ix_pair:False:False:False:False:First,Second",
            ":True:False:False:False:Code");
        declared.Projection.Select(DescribeProjected).Should().Equal(
            "Rank|Rank|False|True",
            "Second|Second|False|True",
            "First|First|False|True",
            "Code|code_col|False|True",
            "Label|label_col|False|False",
            "Score|Score|False|False",
            "Word|Word|False|False",
            "Tone|Tone|True|False");
        DescribeSearch(note.Search).Should().Be("english:True:Text/1/False/");
        note.Lexical!.Fields.Should().Equal(nameof(DescriptorNote.Text));
        var typed = EntityDescriptor.For<DescriptorSearchTyped>();
        DescribeSearch(typed.Search).Should().Be("simple:True:Title/2/False/simple,Code/3/True/simple,Body/2/False/simple",
            "a type-level [Searchable] covers the text members; a member's own keeps its weight and case");
        typed.RequireMember(nameof(DescriptorSearchTyped.Code)).Has(EntityMemberFlags.Searchable).Should().BeTrue();
        typed.RequireMember(nameof(DescriptorSearchTyped.Body)).Has(EntityMemberFlags.Searchable).Should().BeFalse();
        typed.Lexical!.Language.Should().Be("simple");
        var embedded = EntityDescriptor.For<DescriptorEmbedded>();
        embedded.Traits.Should().HaveFlag(Koan.Data.Abstractions.Annotations.EntityTraitKind.Embedded);
        embedded.RequireMember(nameof(DescriptorEmbedded.Internal)).Has(EntityMemberFlags.EmbeddingIgnored).Should().BeTrue();
        DescribeSearch(embedded.Search).Should().Be("english:False:Title/1/False/",
            "an embedded Entity searches its text members, minus the identity, privileged and [EmbeddingIgnore] ones");
        embedded.Lexical.Should().BeNull("only an explicit [Searchable] declares a lexical index");
        var explicitEmbedding = EntityDescriptor.For<DescriptorExplicitEmbedding>();
        explicitEmbedding.Traits.Should().HaveFlag(Koan.Data.Abstractions.Annotations.EntityTraitKind.Embedded);
        explicitEmbedding.RequireMember(nameof(DescriptorExplicitEmbedding.Omitted)).Has(EntityMemberFlags.EmbeddingIgnored).Should().BeTrue();
        policy.Search.Should().BeNull();
        var rule = declared.RequireMember(nameof(DescriptorDeclared.Word)).Declarations.OfType<DescriptorRuleAttribute>().Single();
        (rule.Tone, rule.Weight, rule.Kind, rule.Ceiling).Should().Be((DescriptorTone.Loud, 0.25, typeof(DescriptorFolder), -3L));
        rule.Words.Should().Equal("no", "never");
        var refuse = () => declared.ValidationPlan.Validate(new DescriptorDeclared { Code = "x", Word = "no" });
        refuse.Should().Throw<Exception>("the generated validation declarations run");
        var accept = () => declared.ValidationPlan.Validate(new DescriptorDeclared { Code = "ab", Word = "yes" });
        accept.Should().NotThrow();

        var catalog = EntityDescriptor.BuildCatalog();
        catalog[note.Number].Should().BeSameAs(note);
        catalog[keyed.Number].Should().BeSameAs(keyed);

        // Child edges are the catalog's: it inverts its descriptors' [Parent] members once.
        catalog.ChildEdges(typeof(DescriptorFolder))
            .Where(static edge => edge.ChildType == typeof(DescriptorNote))
            .Select(static edge => (edge.ReferenceProperty, edge.OnDelete))
            .Should().Equal(
                (nameof(DescriptorNote.ArchiveFolderId), Koan.Data.Abstractions.Annotations.DeleteBehavior.SetNull),
                (nameof(DescriptorNote.FolderId), Koan.Data.Abstractions.Annotations.DeleteBehavior.Cascade));
        catalog.HasOnDeletePolicies(typeof(DescriptorFolder)).Should().BeTrue();
        catalog.ChildEdges(typeof(DescriptorKeyed)).Should().BeEmpty();

        // An Entity described after composition (a generic one closed at run time) is admitted on the catalog's next
        // read, and its edge joins the inversion.
        catalog.ChildEdges(typeof(DescriptorFolder)).Should().NotContain(static edge => edge.ChildType == typeof(DescriptorLateChild<int>));
        var late = EntityDescriptor.For(typeof(DescriptorLateChild<int>));
        catalog.ChildEdges(typeof(DescriptorFolder)).Should().Contain(static edge =>
            edge.ChildType == typeof(DescriptorLateChild<int>) && edge.OnDelete == Koan.Data.Abstractions.Annotations.DeleteBehavior.Restrict);
        catalog[late.Number].Should().BeSameAs(late);
    }

    [Theory]
    [InlineData(typeof(DescriptorPrivateIdentity))]
    [InlineData(typeof(DescriptorInitIdentity))]
    public void A_non_public_or_init_only_identity_is_set_through_the_generated_table(Type entityType)
    {
        RuntimeHelpers.RunModuleConstructor(entityType.Module.ModuleHandle);
        EntityDescriptor.BuildCatalog().Descriptors.Select(static d => d.EntityType).Should().Contain(entityType,
            "the generator declares it rather than leaving it to the reflective build");

        var identity = EntityDescriptor.For(entityType).Identity;
        identity.CanWrite.Should().BeTrue();
        var entity = Activator.CreateInstance(entityType)!;
        identity.Set(entity, "assigned");
        identity.Get(entity).Should().Be("assigned");
    }

    [Fact]
    public void EntityCatalog_Descriptors_includes_entities_described_after_catalog_construction()
    {
        var catalog = EntityDescriptor.BuildCatalog();
        catalog.Descriptors.Select(static d => d.EntityType).Should().NotContain(typeof(LateGenericDescriptorRow<Guid>));

        var late = EntityDescriptor.For<LateGenericDescriptorRow<Guid>>();
        catalog.Descriptors.Select(static d => d.EntityType).Should().Contain(late.EntityType);
        catalog[late.Number].Should().BeSameAs(late);
    }

    private static string Describe(EntityMember member)
        => string.Join('|',
            member.Name,
            member.ClrType.FullName,
            member.Property.DeclaringType?.FullName,
            member.Property.ReflectedType?.FullName,
            member.JsonName,
            member.Flags,
            member.CanWrite,
            member.Parent?.FullName,
            member.OnDelete,
            string.Join(',', member.PriorNames),
            member.ColumnName);

    private static string DescribeIndex(IndexSpec index)
        => $"{index.Name}:{index.Unique}:{index.IsPrimaryKey}:{index.Ttl}:{index.FallbackPlainIndex}:{string.Join(',', index.Properties.Select(static p => p.Name))}";

    private static string DescribeSearch(Koan.Data.Core.SearchableSpec? search)
        => search is null ? "none" : $"{search.Language}:{search.HasExplicitAttribute}:{string.Join(',', search.Fields.Select(DescribeSearchField))}";

    private static string DescribeSearchField(Koan.Data.Core.SearchableFieldSpec field)
        => $"{field.Property.Name}/{field.Weight}/{field.CaseSensitive}/{field.Language}";

    private static string DescribeProjected(ProjectedProperty projected)
        => $"{projected.Property.Name}|{projected.ColumnName}|{projected.IsEnum}|{projected.IsIndexed}";

    // An attribute instance by its type and public state, so two constructions of one application compare equal.
    private static string DescribeDeclaration(Attribute attribute)
        => attribute.GetType().Name + "(" + string.Join(", ", attribute.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(static p => p.Name != nameof(Attribute.TypeId) && p.GetIndexParameters().Length == 0)
            .OrderBy(static p => p.Name, StringComparer.Ordinal)
            .Select(p => p.Name + "=" + Format(p.GetValue(attribute)))) + ")";

    private static string Format(object? value)
        => value switch
        {
            null => "null",
            string text => text,
            System.Collections.IEnumerable items => "[" + string.Join(",", items.Cast<object?>().Select(Format)) + "]",
            IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };

    private static object? Sample(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string)) return "sample";
        if (underlying == typeof(Guid)) return new Guid("0191d3a4-0000-7000-8000-000000000001");
        if (underlying == typeof(long)) return 7L;
        if (underlying == typeof(int)) return 3;
        if (underlying == typeof(double)) return 1.5d;
        if (underlying == typeof(DateTimeOffset)) return new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        return underlying.IsValueType ? Activator.CreateInstance(underlying) : null;
    }
}

// An embedded Entity: search falls back to its text members (the test assembly references Koan.Data.AI).
[Koan.Data.AI.Attributes.Embed]
public sealed class DescriptorEmbedded : Entity
{
    public string Title { get; set; } = "";

    [Koan.Data.AI.Attributes.EmbeddingIgnore]
    public string Internal { get; set; } = "";

    [Koan.Data.Abstractions.Annotations.Privileged]
    public string Secret { get; set; } = "";

    public int Count { get; set; }
}

[Koan.Data.AI.Attributes.Embedding(
    Policy = Koan.Data.AI.Attributes.EmbeddingPolicy.Explicit,
    Dimensions = 384,
    Template = "{Title}",
    Properties = ["Title"])]
public sealed class DescriptorExplicitEmbedding : Entity
{
    public string Title { get; set; } = "";

    [Koan.Data.AI.Attributes.EmbeddingIgnore]
    public string Omitted { get; set; } = "";
}

public sealed class LateGenericDescriptorRow<TValue> : Entity
{
    public TValue? Payload { get; set; }
}
