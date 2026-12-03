using AwesomeAssertions;
using Koan.Classification.Crypto;
using Koan.Classification.Pipeline;
using Koan.Core.Scope;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Model;
using Xunit;

namespace Koan.Classification.Tests;

public sealed class ClassificationFieldTransformSpec
{
    // Entities: the bag reads each one's descriptor.
    private sealed class Patient : Entity
    {
        [Pii] public string Name { get; set; } = "";
        [Phi] public string? Diagnosis { get; set; }
        public string Plain { get; set; } = "";
    }

    private sealed class OtherPatient : Entity
    {
        [Pii] public string Name { get; set; } = "";
    }

    // A private or init-only setter is a setter the member table reaches: the read sets the plaintext back through it.
    private sealed class SealedPatient : Entity
    {
        [Pii] public string Ssn { get; private set; } = "";
        [Phi] public string Code { get; init; } = "";
        public void Assign(string ssn) => Ssn = ssn;
    }

    private sealed class ComputedPatient : Entity
    {
        [Pii] public string Masked => "***";
    }

#pragma warning disable KOAN002
    private sealed class BadEntity : Entity
    {
        [Pii] public int Ssn { get; set; }
    }
#pragma warning restore KOAN002

    private static ClassificationFieldTransform Transform(IClassificationKeyProvider? keys = null, Type? entityType = null)
        => new(
            entityType ?? typeof(Patient),
            new AesGcmFieldCipher(),
            keys ?? new EphemeralClassificationKeyProvider(),
            ScopePlan.Empty.Untyped,
            new ClassifiedPropertyBag(entityType ?? typeof(Patient)));

    [Fact]
    public void Encrypts_classified_fields_and_leaves_plain_ones()
    {
        var transform = Transform();
        var patient = new Patient { Name = "Ada", Diagnosis = "influenza", Plain = "ward-3" };
        transform.ApplyOnWrite(patient);
        FieldCipherEnvelope.TryParse(patient.Name, out _).Should().BeTrue();
        FieldCipherEnvelope.TryParse(patient.Diagnosis, out _).Should().BeTrue();
        patient.Plain.Should().Be("ward-3");
    }

    [Fact]
    public void Write_then_read_round_trips()
    {
        var transform = Transform();
        var patient = new Patient { Name = "Ada", Diagnosis = "influenza" };
        transform.ApplyOnWrite(patient);
        transform.ApplyOnRead(patient);
        patient.Name.Should().Be("Ada");
        patient.Diagnosis.Should().Be("influenza");
    }

    [Fact]
    public void Null_and_legacy_plaintext_remain_unchanged()
    {
        var transform = Transform();
        var patient = new Patient { Name = "legacy", Diagnosis = null };
        transform.ApplyOnRead(patient);
        patient.Name.Should().Be("legacy");
        patient.Diagnosis.Should().BeNull();
    }

    [Fact]
    public void Caller_supplied_kfe1_literal_is_encrypted_and_round_trips_losslessly()
    {
        var transform = Transform();
        const string literal = "kfe1:literal-user-input";
        var patient = new Patient { Name = literal };

        transform.ApplyOnWrite(patient);
        patient.Name.Should().NotBe(literal);
        FieldCipherEnvelope.TryParse(patient.Name, out _).Should().BeTrue();

        transform.ApplyOnRead(patient);
        patient.Name.Should().Be(literal);
    }

    [Fact]
    public void Injected_victim_ciphertext_on_write_never_decrypts_to_victim_plaintext()
    {
        var keys = new EphemeralClassificationKeyProvider();
        var transform = Transform(keys);

        var victim = new Patient { Name = "victim-ssn-999" };
        transform.ApplyOnWrite(victim);
        var victimCiphertext = victim.Name;

        var attacker = new Patient { Name = victimCiphertext };
        transform.ApplyOnWrite(attacker);
        attacker.Name.Should().NotBe(victimCiphertext);

        transform.ApplyOnRead(attacker);
        attacker.Name.Should().Be(victimCiphertext);
        attacker.Name.Should().NotBe("victim-ssn-999");
    }

    [Fact]
    public void Cross_field_aad_tamper_fails_decryption()
    {
        var transform = Transform();
        var patient = new Patient { Name = "Ada", Diagnosis = "influenza" };
        transform.ApplyOnWrite(patient);

        // Copy ciphertext produced for Name into Diagnosis on the raw stored object.
        patient.Diagnosis = patient.Name;

        var read = () => transform.ApplyOnRead(patient);
        read.Should().Throw<ClassificationIntegrityException>();
    }

    [Fact]
    public void Cross_entity_aad_tamper_fails_decryption()
    {
        var keys = new EphemeralClassificationKeyProvider();
        var transformPatient = Transform(keys, typeof(Patient));
        var transformOther = Transform(keys, typeof(OtherPatient));

        var patient = new Patient { Name = "victim-secret" };
        transformPatient.ApplyOnWrite(patient);

        var other = new OtherPatient { Name = patient.Name };
        var read = () => transformOther.ApplyOnRead(other);
        read.Should().Throw<ClassificationIntegrityException>();
    }

    [Fact]
    public void Context_scope_bindings_isolate_key_and_aad()
    {
        var keys = new EphemeralClassificationKeyProvider();
        var transform = Transform(keys);
        var tenantAContext = new FieldTransformContext([new ScopeBinding("tenant", "tenant-a", IsolationGrade.Logical)]);
        var tenantBContext = new FieldTransformContext([new ScopeBinding("tenant", "tenant-b", IsolationGrade.Logical)]);

        var patient = new Patient { Name = "Ada" };
        transform.ApplyOnWrite(patient, in tenantAContext);
        var ciphertext = patient.Name;

        var wrongTenantRead = () => transform.ApplyOnRead(new Patient { Name = ciphertext }, in tenantBContext);
        wrongTenantRead.Should().Throw<ClassificationKeyUnavailableException>();

        var hostRead = () => transform.ApplyOnRead(new Patient { Name = ciphertext });
        hostRead.Should().Throw<ClassificationKeyUnavailableException>();

        var rightTenantPatient = new Patient { Name = ciphertext };
        transform.ApplyOnRead(rightTenantPatient, in tenantAContext);
        rightTenantPatient.Name.Should().Be("Ada");
    }

    [Fact]
    public void Raw_transfer_scope_preserves_valid_envelope_and_rejects_malformed_one()
    {
        var transform = Transform();
        var patient = new Patient { Name = "Ada" };
        transform.ApplyOnWrite(patient);
        var stored = patient.Name;

        using (ClassificationRawTransferScope.Enter())
        {
            transform.ApplyOnWrite(patient);
            patient.Name.Should().Be(stored);

            var malformed = new Patient { Name = "kfe1:AAAA" };
            var writeMalformed = () => transform.ApplyOnWrite(malformed);
            writeMalformed.Should().Throw<ClassificationIntegrityException>();
        }
    }

    [Fact]
    public void Empty_string_round_trips_distinctly_from_null()
    {
        var transform = Transform();
        var patient = new Patient { Name = "", Diagnosis = null };
        transform.ApplyOnWrite(patient);
        FieldCipherEnvelope.TryParse(patient.Name, out _).Should().BeTrue();
        transform.ApplyOnRead(patient);
        patient.Name.Should().Be("");
        patient.Diagnosis.Should().BeNull();
    }

    [Fact]
    public void Malformed_reserved_envelope_fails_loudly()
    {
        var transform = Transform();
        var patient = new Patient { Name = "kfe1:AAAA" };
        var read = () => transform.ApplyOnRead(patient);
        read.Should().Throw<ClassificationIntegrityException>();
    }

    [Fact]
    public void Missing_keys_fail_loudly_instead_of_returning_a_tombstone()
    {
        var keys = new EphemeralClassificationKeyProvider();
        var transform = Transform(keys);
        var patient = new Patient { Name = "Ada" };
        transform.ApplyOnWrite(patient);
        keys.Dispose();
        var read = () => transform.ApplyOnRead(patient);
        read.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void Non_string_classified_property_is_rejected_during_plan_construction()
    {
        var act = () => new ClassificationFieldTransform(
            new AesGcmFieldCipher(),
            new EphemeralClassificationKeyProvider(),
            ScopePlan.Empty.Untyped,
            new ClassifiedPropertyBag(typeof(BadEntity)));
        act.Should().Throw<NotSupportedException>().WithMessage("*string properties only*");
    }

    [Fact]
    public void Private_and_init_only_setters_round_trip()
    {
        var transform = Transform(entityType: typeof(SealedPatient));
        var patient = new SealedPatient { Code = "Z99" };
        patient.Assign("123-45-6789");
        transform.ApplyOnWrite(patient);
        FieldCipherEnvelope.TryParse(patient.Ssn, out _).Should().BeTrue();
        FieldCipherEnvelope.TryParse(patient.Code, out _).Should().BeTrue();
        transform.ApplyOnRead(patient);
        patient.Ssn.Should().Be("123-45-6789");
        patient.Code.Should().Be("Z99");
    }

    [Fact]
    public void Get_only_classified_property_is_refused_with_the_correction()
    {
        var act = () => new ClassifiedPropertyBag(typeof(ComputedPatient));
        act.Should().Throw<InvalidOperationException>().WithMessage("*Masked*must declare a setter*");
    }
}
