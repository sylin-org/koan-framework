namespace Koan.Data.Abstractions;

/// <summary>
/// Marks a factory whose records live in a physical store. Provider identity, naming and the physical-store
/// identity members live on <see cref="IAdapterFactory"/>; this marker carries no additional contract.
/// </summary>
public interface IRecordStoreFactory : IAdapterFactory
{
}
