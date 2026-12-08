namespace Koan.Testing.Integration;

/// <summary>
/// A shared test fixture (class, collection) that owns a Koan host. A fixture's own flow never reaches its tests, so a
/// test that takes a fixture declaring this runs inside the fixture's host: the per-test entry binds it (T4). A test
/// that starts its own host binds that one on top.
/// </summary>
public interface IKoanHostFixture
{
    /// <summary>The fixture host's provider, or <see langword="null"/> while it has none (an unavailable backing store).</summary>
    IServiceProvider? Services { get; }
}
