using System;
using System.Collections.Generic;
using System.IO;
using Koan.Testing.Shared;
using Microsoft.Data.Sqlite;

namespace Koan.Tests.Cache.CrossEngine.Specs;

/// <summary>
/// Runs <see cref="CrossEngineCacheBehaviorSpecBase"/> against the SQLite-backed store.
/// </summary>
/// <remarks>
/// The SQLite adapter is referenced as a NuGet-style package reference in this project's
/// csproj — <c>services.AddKoan()</c> picks it up via reflective auto-registrar discovery.
/// Only configuration distinguishes this spec from <see cref="MemoryEngineSpec"/>: the
/// <c>LocalProvider</c> pin and the database path. No service-collection wiring, no manual
/// <c>Initialize(...)</c>. This is the Reference = Intent contract under test.
/// </remarks>
public sealed class SqliteEngineSpec : CrossEngineCacheBehaviorSpecBase
{
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"koan-cache-crossengine-{Guid.NewGuid():N}.db");

    protected override string LocalProvider => "sqlite";

    protected override IEnumerable<(string Key, string Value)> ExtraSettings()
    {
        yield return ("Koan:Cache:Adapters:Sqlite:DatabasePath", _databasePath);
    }

    // The conformance base is IAsyncLifetime, and xunit disposes through DisposeAsync alone: the host goes first, then the file.
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection.ClearAllPools();
        KoanTestFolder.DeleteDatabase(_databasePath);
    }
}
