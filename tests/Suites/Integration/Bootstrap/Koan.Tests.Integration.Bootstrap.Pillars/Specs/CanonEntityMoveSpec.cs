using AwesomeAssertions;
using Koan.Canon;
using Koan.Core;
using Koan.Data.Core;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Tests.Integration.Bootstrap.Pillars.Specs;

/// <summary>
/// Dogfood #23, end to end through a real <c>AddKoan()</c> host: <c>Data.Move</c> fingerprints each source row as read,
/// copies it, re-reads the source and deletes only the rows whose fingerprint is unchanged. A <see cref="CanonEntity"/>
/// loads identically twice, so moving one across partitions removes the source row and reports no conflict.
/// <para>Red without the fix: delete the "same id is not canonization activity" early return in
/// <c>CanonMetadata.AssignCanonicalId</c>. Every load then re-stamps <c>CanonizedAt</c> (the stored document restores
/// <c>Metadata</c>, then <c>CanonEntity.Id</c>'s setter assigns the same id again), the confirming re-read fingerprints
/// differently from the copied row, and the Move keeps the source row as a conflict: <c>DeletedCount</c> is 0.</para>
/// </summary>
public sealed class CanonEntityMoveSpec
{
    public sealed class MovedContact : CanonEntity
    {
        [MatchKey]
        public string Email { get; set; } = "";
    }

    [Fact(DisplayName = "Data.Move of a canon entity across partitions deletes the source row with no conflicts")]
    public async Task Move_of_a_canon_entity_deletes_the_source_row()
    {
        await using var host = await PillarHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .StartAsync();

        var suffix = Guid.NewGuid().ToString("N");
        var hot = $"hot-{suffix}";
        var archive = $"archive-{suffix}";
        var id = $"contact-23-{suffix}";

        using (EntityContext.Partition(hot))
        {
            var contact = new MovedContact { Id = id, Email = "move@example.test" };
            contact.Metadata.SetOrigin("crm");
            contact.Metadata.SetTag("source", "dogfood-23");
            await contact.Save();
        }

        var result = await Data<MovedContact, string>.Move()
            .From(partition: hot)
            .To(partition: archive)
            .Run();

        result.CopiedCount.Should().Be(1);
        result.Conflicts.Should().BeEmpty("an unchanged canon entity re-reads with the fingerprint it was copied with");
        result.DeletedCount.Should().Be(1, "Move removes the source row once the destination holds it");

        (await Data<MovedContact, string>.Get(id, hot)).Should().BeNull("the source partition no longer holds the row");
        var moved = await Data<MovedContact, string>.Get(id, archive);
        moved.Should().NotBeNull();
        moved!.Email.Should().Be("move@example.test");
        moved.Metadata.Origin.Should().Be("crm");
    }
}
