using Koan.Data.Connector.Firebird.Tests;
using Xunit;

// Spec classes run in parallel (T6, R103): each spec boots its own host, bound to its own test flow, and keeps its rows
// apart by partition; the one container is shared across the assembly.
[assembly: AssemblyFixture(typeof(FirebirdFixture))]
