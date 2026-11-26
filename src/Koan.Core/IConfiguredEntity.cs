namespace Koan.Core;

/// <summary>
/// Declares domain lifecycle, state transitions, schedules, event handlers, or analytics rules directly on an Entity.
/// Discovered at compile time by RegistrySourceGenerator and invoked once per host inside AddKoan()'s KoanCompositionScope.
/// </summary>
public interface IConfiguredEntity
{
    static abstract void Configure();
}
