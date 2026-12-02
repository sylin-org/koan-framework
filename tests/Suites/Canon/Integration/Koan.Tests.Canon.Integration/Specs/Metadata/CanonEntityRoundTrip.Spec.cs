using Koan.Data.Core.Polymorphism;

namespace Koan.Tests.Canon.Unit.Specs.Metadata;

/// <summary>
/// Dogfood #23: <c>Data.Move</c> fingerprints each source row as read, copies it, then re-reads the source and deletes
/// only rows whose fingerprint is unchanged. A <see cref="CanonEntity"/> whose metadata forgot its private-set state on
/// load (or re-stamped <see cref="CanonMetadata.CanonizedAt"/>) never fingerprinted the same twice, so the source row
/// was kept and reported as a conflict on every move. Two loads of one stored document must now be identical.
/// <para>The root cause is <c>CanonMetadata.AssignCanonicalId</c>: the document carries <c>Metadata</c> before <c>Id</c>,
/// so a load restores the stored <c>CanonizedAt</c> and then <c>CanonEntity.Id</c>'s setter assigned the same id again,
/// which re-stamped it. Red without the fix: delete the "same id is not canonization activity" early return in
/// <c>AssignCanonicalId</c> and <c>CanonizedAt.Should().Be(canonizedAt)</c> fails. The <c>[JsonInclude]</c> attributes
/// are hardening for serializers other than the Entity document contract, which already restores non-public setters, so
/// removing them alone does not turn this spec red.</para>
/// </summary>
public sealed class CanonEntityRoundTripSpec
{
    public sealed class MovedContact : CanonEntity
    {
        public string Email { get; set; } = "";
    }

    [Fact(DisplayName = "a stored canon entity loads identically twice, so Data.Move can confirm and delete the source row")]
    public async Task Stored_canon_entity_loads_identically_twice()
    {
        var contact = new MovedContact { Id = "contact-23", Email = "move@example.test" };
        contact.Metadata.SetOrigin("crm");
        contact.Metadata.SetTag("source", "dogfood-23");
        var canonizedAt = contact.Metadata.CanonizedAt;

        // The stored document, exactly as an Entity store persists it.
        var stored = EntityJsonSerialization.SerializeDocument(contact);

        // Move's first read (fingerprinted before the copy) ...
        var firstRead = Load(stored);
        var firstFingerprint = EntityJsonSerialization.SerializeDocument(firstRead);

        // ... and its confirming re-read, a moment later.
        await Task.Delay(TimeSpan.FromMilliseconds(50));
        var secondRead = Load(stored);
        var secondFingerprint = EntityJsonSerialization.SerializeDocument(secondRead);

        firstRead.Metadata.CanonicalId.Should().Be("contact-23");
        firstRead.Metadata.Origin.Should().Be("crm", "Origin is persisted state and must survive a load");
        firstRead.Metadata.CanonizedAt.Should().Be(canonizedAt, "a load must not re-stamp CanonizedAt");
        secondRead.Metadata.CanonizedAt.Should().Be(canonizedAt);
        secondFingerprint.Should().Be(firstFingerprint,
            "Data.Move deletes the source row only when the re-read row fingerprints the same as the copied one");
    }

    private static MovedContact Load(string stored)
        => (MovedContact)EntityJsonSerialization.DeserializeDocument(stored, typeof(MovedContact));
}
