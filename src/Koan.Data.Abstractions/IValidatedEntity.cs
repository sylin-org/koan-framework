namespace Koan.Data.Abstractions;

/// <summary>
/// Allows an entity to perform domain validation during persistence before storage transforms and writes.
/// </summary>
public interface IValidatedEntity
{
    void Validate();
}
