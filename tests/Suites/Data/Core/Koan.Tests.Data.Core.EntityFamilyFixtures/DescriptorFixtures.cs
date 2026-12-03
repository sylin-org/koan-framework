using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Data.Core.Optimization;
using Koan.Data.Core.Relationships;

namespace Koan.Tests.Data.Core.EntityFamilyFixtures;

// Entities whose descriptors the registry generator emits; the equality spec builds each again by reflection and
// compares. Between them they exercise every rule of the member table.

[DataSource("fixtures")]
[DataAdapter("memory")]
[Storage(Name = "descriptor_folders", Namespace = "fx")]
[StreamChanges]
public class DescriptorFolder : Entity<Guid>
{
    public string Name { get; set; } = "";
}

public class DescriptorNote : Entity<long>
{
    [Parent<DescriptorFolder>(OnDelete = DeleteBehavior.Cascade)]
    public Guid FolderId { get; set; }

    [Parent(typeof(DescriptorFolder), OnDelete = DeleteBehavior.SetNull)]
    public Guid? ArchiveFolderId { get; set; }

    [Version]
    public long Revision { get; set; }

    [RenamedFrom("Body")]
    [Searchable]
    public string Text { get; set; } = "";

    [JsonPropertyName("note_title")]
    [RenamedFrom("Heading")]
    [RenamedFrom("Caption")]
    public string Title { get; set; } = "";

    [Ttl]
    public DateTimeOffset? ExpiresAt { get; set; }

    [Privileged]
    public int Risk { get; set; }

    [Pii]
    public string Email { get; set; } = "";

    [NotMapped]
    public string Computed => Title + Text;

    [IgnoreStorage]
    public string Scratch { get; set; } = "";

    public string Stamp { get; init; } = "";

    public string ReadOnlyLabel => "label";

    public string PrivateSetter { get; private set; } = "";

    public string this[int index] => index.ToString();
}

public class DescriptorKeyed : IEntity<string>
{
    [Identifier]
    public string Code { get; set; } = "";

    public string Id => Code;

    [ConcurrencyToken]
    public string? ETag { get; set; }
}

public abstract class DescriptorShapeBase : Entity
{
    public virtual string Label { get; set; } = "";

    [Searchable]
    public virtual string Summary { get; set; } = "";
}

public sealed class DescriptorCircle : DescriptorShapeBase
{
    public override string Summary { get; set; } = "";

    public double Radius { get; set; }
}

// Identities whose setter generated code cannot assign directly: the member table reaches each through an
// UnsafeAccessor, so neither leaves the generated path.
public class DescriptorPrivateIdentity : IEntity<string>
{
    public string Id { get; private set; } = "";

    public string Name { get; set; } = "";
}

public class DescriptorInitIdentity : IEntity<string>
{
    public string Id { get; init; } = "";

    public string Name { get; set; } = "";
}

// The adapter rule, once for both builds: [SourceAdapter] before [DataAdapter], and a blank name is none (as is a
// blank [DataSource]).
[SourceAdapter("sqlite")]
[DataAdapter("memory")]
[DataSource("  fixtures  ")]
public class DescriptorBothAdapters : Entity
{
    public string Name { get; set; } = "";
}

[SourceAdapter("  ")]
[DataAdapter("memory")]
[DataSource(" ")]
public class DescriptorBlankAdapter : Entity
{
    public string Name { get; set; } = "";
}

// The policy a type declares on itself: its own [Storage] layout, read-only flag and partition opt-out,
// [FrameworkEntity], and [OptimizeStorage].
[DataSource("fixtures")]
[Storage(Layout = StorageLayout.Columns, ReadOnly = true, IgnoreAmbientPartition = true)]
[FrameworkEntity]
[OptimizeStorage(StorageOptimizationType.None, "kept as text")]
public class DescriptorPolicy : Entity
{
    public string Name { get; set; } = "";
}

// Hygiene, timestamps and a [Ttl] whose own [ExpiresAfter] comes before the type's.
[ExpiresAfter(3600)]
public class DescriptorStamped : Entity
{
    [Trim, Lowercase]
    public string Handle { get; set; } = "";

    [Uppercase]
    public string Code { get; set; } = "";

    [Trim]
    public string Sealed { get; private set; } = "";

    [Koan.Data.Abstractions.Annotations.Timestamp]
    public DateTimeOffset CreatedAt { get; set; }

    [Koan.Data.Abstractions.Annotations.Timestamp(OnSave = true)]
    public DateTimeOffset UpdatedAt { get; set; }

    [Ttl, ExpiresAfter("30m")]
    public DateTimeOffset? ExpiresAt { get; set; }
}

// A [Ttl] on a DateTime whose duration is the type's [ExpiresAfter].
[ExpiresAfter(90)]
public class DescriptorTypeTtl : Entity
{
    [Ttl]
    public DateTime ExpiresAt { get; set; }
}

// A generic Entity: no generator can declare a closed construction, so a host's catalog admits it once it is described.
public sealed class DescriptorLateChild<T> : Entity
{
    [Parent<DescriptorFolder>(OnDelete = DeleteBehavior.Restrict)]
    public Guid? FolderId { get; set; }
}

// A declaration the descriptor refuses (a [Version] of an unsupported type). The host still runs: composition warns,
// and the Entity refuses its own first use.
#pragma warning disable KOAN010
public class DescriptorInvalidVersion : Entity
{
    [Version]
    public DateTime Stamp { get; set; }
}
#pragma warning restore KOAN010

// An index naming a field the Entity does not have: the Entity serves without it, and composition warns once.
[Index(Name = "IX_Ghost", Fields = ["Title", "Missing"])]
public class DescriptorGhostIndex : Entity
{
    public string Title { get; set; } = "";
}

// The same, marked Required: the Entity refuses its first use with the same sentence.
[Index(Name = "IX_GhostRequired", Fields = ["Missing"], Required = true)]
public class DescriptorGhostRequiredIndex : Entity
{
    public string Title { get; set; } = "";
}

// Declarations the descriptor folds (data 2): the generator re-emits each application as a construction, the reflective
// build reads it, and the fold gives both the same indexes, columns, storage name and validation.
public enum DescriptorTone
{
    Quiet,
    Loud = 5,
}

// A validation attribute with every kind of argument the routine writes: an enum, a double, a params array, a type and
// a negative long.
[AttributeUsage(AttributeTargets.Property)]
public sealed class DescriptorRuleAttribute(DescriptorTone tone, double weight, params string[] words) : ValidationAttribute
{
    public DescriptorTone Tone { get; } = tone;
    public double Weight { get; } = weight;
    public string[] Words { get; } = words;
    public Type? Kind { get; set; }
    public long Ceiling { get; set; }

    public override bool IsValid(object? value) => value is not string text || !Words.Contains(text);
}

public abstract class DescriptorDeclaredBase : Entity
{
    [Index(Name = "ix_rank")]
    public virtual int Rank { get; set; }
}

[StorageName("declared_rows")]
[Index(Name = "ix_pair", Fields = new[] { nameof(First), nameof(Second) })]
[Unique(Fields = new[] { nameof(Code) })]
public class DescriptorDeclared : DescriptorDeclaredBase
{
    // The base declaration's [Index] is inherited through the override.
    public override int Rank { get; set; }

    [Index(Group = "g", Order = 2)]
    public string Second { get; set; } = "";

    [Index(Group = "g", Order = 1)]
    public string First { get; set; } = "";

    [Unique, Column("code_col"), Required, StringLength(10, MinimumLength = 2)]
    public string Code { get; set; } = "";

    [StorageName("label_col")]
    public string Label { get; set; } = "";

    [Range(typeof(decimal), "0", "10")]
    public decimal Score { get; set; }

    [DescriptorRule(DescriptorTone.Loud, 0.25, "no", "never", Kind = typeof(DescriptorFolder), Ceiling = -3L)]
    public string Word { get; set; } = "";

    public DescriptorTone Tone { get; set; }

    [Index, Ttl(Name = "ix_expiry")]
    public DateTimeOffset? ExpiresAt { get; set; }
}

// A type-level [Searchable]: it covers the text members, and a member's own [Searchable] keeps its settings.
[Searchable(Weight = 2, Language = "simple")]
public class DescriptorSearchTyped : Entity
{
    public string Title { get; set; } = "";

    [Searchable(Weight = 3, CaseSensitive = true)]
    public string Code { get; set; } = "";

    public string Body { get; set; } = "";

    public int Count { get; set; }
}

// Rule 1: a base type's [Storage] names the child's storage but declares no policy for it. The child's trait is a
// custom IEntityTraitAttribute, a declaration the generated registration constructs like any other.
[Storage(Name = "stored_rows", Layout = StorageLayout.Columns, ReadOnly = true)]
public abstract class DescriptorStoredBase : Entity
{
    public string Name { get; set; } = "";
}

[DescriptorTrait]
public class DescriptorStoredChild : DescriptorStoredBase
{
    public string? Note { get; set; }
}

[AttributeUsage(AttributeTargets.Class)]
public sealed class DescriptorTraitAttribute : Attribute, IEntityTraitAttribute
{
    public EntityTraitKind Traits => EntityTraitKind.Audited;
}
