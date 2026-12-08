using Xunit;

namespace Koan.Identity.Tests;

/// <summary>
/// Shares one offline store across the Identity specs so durable reconciliation and audit facts remain visible
/// between test classes. Collection serialization protects the shared store; the fixture declares
/// <see cref="Koan.Testing.Integration.IKoanHostFixture"/>, so each test runs inside its host and a newer or failed
/// host a fact starts cannot change later Entity routing.
/// </summary>
[CollectionDefinition("identity")]
public sealed class IdentityCollection : ICollectionFixture<IdentityHostFixture>;
