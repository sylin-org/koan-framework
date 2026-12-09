using Koan.Testing.Containers;
using Xunit;

// ARCH-0091: one Redis container shared across the whole assembly (started once before any test, disposed after all).
// Spec classes run in parallel (T6, R103): cache nodes share one L2 and one pub/sub channel, and each spec isolates by
// its own key, tag and channel tokens.
[assembly: AssemblyFixture(typeof(RedisFixture))]
