namespace Koan.Data.Abstractions;

/// <summary>A repository whose store may assign the identity (a SQLite rowid, an identity column).</summary>
public interface IStoreGeneratedIdentity
{
    /// <summary>Whether the store can generate identities for <paramref name="keyType"/>.</summary>
    bool CanGenerate(Type keyType) => false;

    /// <summary>Whether the store, not the application, assigns this Entity's identity on this route. May read the
    /// catalog to bind its plan; never writes and never provisions.</summary>
    ValueTask<bool> IdentityIsStoreGenerated(CancellationToken ct);
}
