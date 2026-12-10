using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Koan.Classification.Crypto;
using Koan.Classification.Infrastructure;
using Koan.Core.Scope;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace Koan.Classification.Pipeline;

/// <summary>Encrypts classified string properties on a persisted clone and restores them on materialization.</summary>
internal sealed class ClassificationFieldTransform : IFieldTransform
{
    private const byte AadVersion = 0x01;
    private const int StackAadLimit = 512;

    private readonly IFieldCipher _cipher;
    private readonly IClassificationKeyProvider _keys;
    private readonly SubjectScope _scope;
    private readonly Entry[] _entries;

    private readonly record struct Entry(ClassifiedFieldDescriptor Descriptor, byte[] AadPrefix);

    public ClassificationFieldTransform(
        IFieldCipher cipher,
        IClassificationKeyProvider keys,
        SubjectScope scope,
        ClassifiedPropertyBag bag)
        : this(
            bag.Descriptors.Count > 0
                ? bag.Descriptors[0].Property.DeclaringType ?? typeof(object)
                : typeof(object),
            cipher,
            keys,
            scope,
            bag)
    {
    }

    public ClassificationFieldTransform(
        Type entityType,
        IFieldCipher cipher,
        IClassificationKeyProvider keys,
        SubjectScope scope,
        ClassifiedPropertyBag bag)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(cipher);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(bag);

        _cipher = cipher;
        _keys = keys;
        _scope = scope;

        var rootTypeName = EntityDescriptor.TryFor(entityType, out var shape)
            ? (shape.RootType.FullName ?? shape.RootType.Name)
            : (entityType.FullName ?? entityType.Name);
        var rootBytes = Encoding.UTF8.GetBytes(rootTypeName);

        var entries = new Entry[bag.Descriptors.Count];
        for (var i = 0; i < bag.Descriptors.Count; i++)
        {
            var descriptor = bag.Descriptors[i];
            if (descriptor.Property.PropertyType != typeof(string))
                throw new NotSupportedException(
                    $"[Classified] property '{descriptor.Property.DeclaringType?.Name}.{descriptor.Property.Name}' is " +
                    $"'{descriptor.Property.PropertyType.Name}', but field-at-rest protection supports writable string properties only.");

            var storagePropName = descriptor.ColumnName;
            var propBytes = Encoding.UTF8.GetBytes(storagePropName);
            var prefix = new byte[1 + 4 + rootBytes.Length + 4 + propBytes.Length];
            var span = prefix.AsSpan();
            span[0] = AadVersion;
            BinaryPrimitives.WriteInt32BigEndian(span.Slice(1, 4), rootBytes.Length);
            rootBytes.CopyTo(span.Slice(5));
            var propOffset = 5 + rootBytes.Length;
            BinaryPrimitives.WriteInt32BigEndian(span.Slice(propOffset, 4), propBytes.Length);
            propBytes.CopyTo(span.Slice(propOffset + 4));

            entries[i] = new Entry(descriptor, prefix);
        }

        _entries = entries;
    }

    public void ApplyOnWrite(object entity) => ApplyOnWrite(entity, FieldTransformContext.Empty);

    public void ApplyOnWrite(object entity, in FieldTransformContext context)
    {
        string? scopeKey = null;
        byte[]? scopeBytes = null;
        ClassificationDataKey? activeKey = null;
        var rawTransfer = ClassificationRawTransferScope.IsActive;
        Span<byte> stackAad = stackalloc byte[StackAadLimit];

        foreach (var entry in _entries)
        {
            // A nested member (SEC-0045) is written on copies of the objects its path reaches, never on the caller's.
            if (entry.Descriptor.Owners is { } owners)
            {
                foreach (var owner in owners(entity, true))
                    Encrypt(entry, owner, rawTransfer, in context, ref scopeKey, ref scopeBytes, ref activeKey, stackAad);
                continue;
            }

            Encrypt(entry, entity, rawTransfer, in context, ref scopeKey, ref scopeBytes, ref activeKey, stackAad);
        }
    }

    private void Encrypt(
        Entry entry,
        object owner,
        bool rawTransfer,
        in FieldTransformContext context,
        ref string? scopeKey,
        ref byte[]? scopeBytes,
        ref ClassificationDataKey? activeKey,
        Span<byte> stackAad)
    {
        if (entry.Descriptor.Getter(owner) is not string plaintext) return;
        if (rawTransfer && plaintext.StartsWith(FieldCipherEnvelope.Magic, StringComparison.Ordinal))
        {
            if (!FieldCipherEnvelope.TryParse(plaintext, out _))
                throw new ClassificationIntegrityException("Classified field uses the reserved envelope prefix but is malformed.");
            return;
        }

        scopeKey ??= ResolveScopeKey(in context, "classification field write");
        scopeBytes ??= Encoding.UTF8.GetBytes(scopeKey);
        activeKey ??= _keys.GetActiveKey(scopeKey);

        var totalAadLength = entry.AadPrefix.Length + 4 + scopeBytes.Length;
        var rented = totalAadLength > stackAad.Length ? ArrayPool<byte>.Shared.Rent(totalAadLength) : null;
        try
        {
            var aad = rented is not null ? rented.AsSpan(0, totalAadLength) : stackAad[..totalAadLength];
            WriteAad(entry.AadPrefix, scopeBytes, aad);
            var envelope = _cipher.Encrypt(Encoding.UTF8.GetBytes(plaintext), activeKey.Value, aad);
            entry.Descriptor.Setter(owner, envelope.Serialize());
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public void ApplyOnRead(object entity) => ApplyOnRead(entity, FieldTransformContext.Empty);

    public void ApplyOnRead(object entity, in FieldTransformContext context)
    {
        string? scopeKey = null;
        byte[]? scopeBytes = null;
        Span<byte> stackAad = stackalloc byte[StackAadLimit];

        foreach (var entry in _entries)
        {
            if (entry.Descriptor.Owners is { } owners)
            {
                foreach (var owner in owners(entity, false))
                    Decrypt(entry, owner, in context, ref scopeKey, ref scopeBytes, stackAad);
                continue;
            }

            Decrypt(entry, entity, in context, ref scopeKey, ref scopeBytes, stackAad);
        }
    }

    private void Decrypt(
        Entry entry,
        object owner,
        in FieldTransformContext context,
        ref string? scopeKey,
        ref byte[]? scopeBytes,
        Span<byte> stackAad)
    {
        if (entry.Descriptor.Getter(owner) is not string stored) return;
        if (!stored.StartsWith(FieldCipherEnvelope.Magic, StringComparison.Ordinal)) return;
        if (!FieldCipherEnvelope.TryParse(stored, out var envelope))
            throw new ClassificationIntegrityException("Classified field envelope is malformed.");

        scopeKey ??= ResolveScopeKey(in context, "classification field read");
        scopeBytes ??= Encoding.UTF8.GetBytes(scopeKey);

        var totalAadLength = entry.AadPrefix.Length + 4 + scopeBytes.Length;
        var rented = totalAadLength > stackAad.Length ? ArrayPool<byte>.Shared.Rent(totalAadLength) : null;
        try
        {
            var aad = rented is not null ? rented.AsSpan(0, totalAadLength) : stackAad[..totalAadLength];
            WriteAad(entry.AadPrefix, scopeBytes, aad);
            var plaintext = _cipher.Decrypt(envelope, _keys.GetForDecrypt(envelope.KeyId, scopeKey), aad);
            entry.Descriptor.Setter(owner, Encoding.UTF8.GetString(plaintext));
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private string ResolveScopeKey(in FieldTransformContext context, string operation)
    {
        if (context.ScopeBindings is { Count: > 0 })
            return ClassificationKeyScope.From(context.ScopeBindings);

        if (!_scope.IsEmpty)
            return ClassificationKeyScope.From(_scope.Bind(operation));

        return ClassificationKeyScope.Host;
    }

    private static void WriteAad(byte[] prefix, byte[] scopeBytes, Span<byte> destination)
    {
        prefix.CopyTo(destination);
        BinaryPrimitives.WriteInt32BigEndian(destination.Slice(prefix.Length, 4), scopeBytes.Length);
        scopeBytes.CopyTo(destination.Slice(prefix.Length + 4));
    }
}
