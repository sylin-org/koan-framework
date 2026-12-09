using Koan.Testing.Containers;
using Xunit;

// ARCH-0091: one JSON temp-directory fixture shared across the whole assembly (created once before any
// test, removed after all).
// Serial for one reason outside this suite: JsonFixture.SettingsForBoot keeps the per-boot directory in a shared field, so
// two classes booting at once can be handed the same store directory (Koan.Testing.Containers owns the fix).
[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AssemblyFixture(typeof(JsonFixture))]
