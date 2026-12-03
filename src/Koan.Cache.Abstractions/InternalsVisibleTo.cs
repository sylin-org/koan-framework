using System.Runtime.CompilerServices;

// The cache layer builds every CacheDeadline; a store only receives one.
[assembly: InternalsVisibleTo("Koan.Cache")]
[assembly: InternalsVisibleTo("Koan.Tests.Cache.Topology")]
