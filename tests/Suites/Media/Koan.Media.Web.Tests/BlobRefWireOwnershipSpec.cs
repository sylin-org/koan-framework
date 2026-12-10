using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Core.Model;
using Koan.Storage;
using Koan.Storage.Abstractions;
using Koan.Storage.Model;
using Koan.Testing.Integration;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Media.Web.Tests;

public sealed class BlobRefWireOwnershipSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A caller cannot make the framework delete a stored object it did not upload by naming that object's key in a request body.
    [Fact]
    public async Task A_request_body_naming_another_callers_blob_cannot_make_the_framework_delete_it()
    {
        var root = Path.Combine(Path.GetTempPath(), "koan-blobref-wire-tests-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                ["Koan:Storage:Providers:Local:BasePath"] = root,
                ["Koan:Storage:DefaultProfile"] = "test",
                ["Koan:Storage:Profiles:test:Provider"] = "local",
                ["Koan:Storage:Profiles:test:Container"] = "media",
            };

            await using var host = await KoanWebTestHost.Start(settings: settings, ct: Ct);
            var storage = host.Services.GetRequiredService<IStorageService>();

            var victim = await BlobRef.Store(Encoding.UTF8.GetBytes("victim-bytes"), "victim.bin", ct: Ct);
            (await storage.Exists("", victim.Container!, victim.Key, Ct)).Should().BeTrue();

            var client = host.Client;
            using var created = await client.PostAsJsonAsync(
                "/api/wire-owned-docs",
                new { file = new { key = victim.Key, container = victim.Container, name = "victim.bin" } },
                Ct);

            if (created.IsSuccessStatusCode)
            {
                var body = JsonNode.Parse(await created.Content.ReadAsStringAsync(Ct));
                var id = body?["id"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(id))
                {
                    using var deleted = await client.DeleteAsync($"/api/wire-owned-docs/{id}", Ct);
                }
            }

            (await storage.Exists("", victim.Container!, victim.Key, Ct))
                .Should().BeTrue("a reference named in a request body is not ownership of the stored object");
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch { /* best-effort temp cleanup */ }
        }
    }
}

public sealed class WireOwnedDocument : Entity
{
    public BlobRef? File { get; set; }
}

[Route("api/wire-owned-docs")]
public sealed class WireOwnedDocumentsController : EntityController<WireOwnedDocument>;
