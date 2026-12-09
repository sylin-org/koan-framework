using Koan.Testing.Containers;
using Xunit;

// ARCH-0091: one JSON temp-directory fixture shared across the whole assembly; each boot gets its own store directory.
[assembly: AssemblyFixture(typeof(JsonFixture))]
