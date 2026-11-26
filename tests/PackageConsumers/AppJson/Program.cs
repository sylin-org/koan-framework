using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

if (args.Length != 1)
{
    throw new ArgumentException("Expected one workspace path argument.");
}

var workspace = Path.GetFullPath(args[0]);
Directory.CreateDirectory(workspace);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    EnvironmentName = "Test"
});
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Koan:Environment"] = "Test",
    ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
    ["Koan:Data:Sources:Default:Adapter"] = "json",
    ["Koan:Data:Sources:Default:json:DirectoryPath"] = workspace,
    ["Koan:Data:Sources:Default:json:Layout"] = "IndividualFiles",
    ["Koan:Data:Sources:Default:json:IndividualFilePath"] = "{id}/article.json"
});
builder.Services.AddKoan();

await using var app = builder.Build();
await app.StartAsync();
using var hostScope = AppHost.PushScope(app.Services);

try
{
    var server = app.Services.GetRequiredService<IServer>();
    var address = server.Features.Get<IServerAddressesFeature>()?.Addresses.SingleOrDefault()
        ?? throw new InvalidOperationException("Kestrel did not publish a listening address.");
    using var client = new HttpClient { BaseAddress = new Uri(address) };

    const string id = "reviewed-article";
    var articlePath = Path.Combine(workspace, id, "article.json");
    var mediaPath = Path.Combine(workspace, id, "media", "keep.txt");

    using (var created = await client.PostAsync(
        "/api/articles",
        new StringContent("""{"id":"reviewed-article","title":"Created through HTTP"}""", Encoding.UTF8, "application/json")))
    {
        created.EnsureSuccessStatusCode();
    }
    Require(File.Exists(articlePath), "HTTP create did not write {id}/article.json.");

    using (var fetched = await client.GetAsync($"/api/articles/{id}"))
    {
        fetched.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await fetched.Content.ReadAsStringAsync())!.AsObject();
        Require(Value(body, "title") == "Created through HTTP", "HTTP read returned the wrong article.");
    }

    var throughStatics = await Article.Get(id)
        ?? throw new InvalidOperationException("Entity<T>.Get did not route to the JSON repository.");
    throughStatics.Title = "Saved through Entity statics";
    await throughStatics.Save();

    var external = JsonNode.Parse(await File.ReadAllTextAsync(articlePath))!.AsObject();
    external["corpus"] = "imported";
    external["arbitrary"] = new JsonObject { ["rank"] = 7 };
    await File.WriteAllTextAsync(articlePath, external.ToJsonString());

    var externallyEdited = await Article.Get(id)
        ?? throw new InvalidOperationException("Entity<T>.Get did not observe the external file edit.");
    Require(externallyEdited.Metadata["corpus"].GetString() == "imported",
        "JsonExtensionData did not materialize an unknown scalar field.");
    Require(externallyEdited.Metadata["arbitrary"].GetProperty("rank").GetInt32() == 7,
        "JsonExtensionData did not materialize an unknown object field.");
    externallyEdited.Title = "Unknown fields preserved";
    await externallyEdited.Save();

    var persisted = JsonNode.Parse(await File.ReadAllTextAsync(articlePath))!.AsObject();
    Require(Value(persisted, "corpus") == "imported", "Entity save discarded an unknown scalar field.");
    Require(Property(persisted, "arbitrary")?["rank"]?.GetValue<int>() == 7,
        "Entity save discarded an unknown object field.");
    Require(Property(persisted, nameof(Article.Metadata)) is null,
        "JsonExtensionData was persisted as a wrapper property.");

    persisted["title"] = "Updated through HTTP";
    using (var updated = await client.PostAsync(
        "/api/articles",
        new StringContent(persisted.ToJsonString(), Encoding.UTF8, "application/json")))
    {
        updated.EnsureSuccessStatusCode();
    }
    using (var fetched = await client.GetAsync($"/api/articles/{id}"))
    {
        fetched.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await fetched.Content.ReadAsStringAsync())!.AsObject();
        Require(Value(body, "title") == "Updated through HTTP", "HTTP update was not persisted.");
        Require(Value(body, "corpus") == "imported", "HTTP update discarded extension data.");
    }

    Directory.CreateDirectory(Path.GetDirectoryName(mediaPath)!);
    await File.WriteAllTextAsync(mediaPath, "application-owned media");
    using (var deleted = await client.DeleteAsync($"/api/articles/{id}"))
    {
        deleted.EnsureSuccessStatusCode();
    }
    Require(!File.Exists(articlePath), "HTTP delete did not remove article.json.");
    Require(File.Exists(mediaPath), "HTTP delete removed application-owned sibling media.");
    Require(await Article.Get(id) is null, "Entity statics still returned the deleted article.");

    Console.WriteLine("PACKAGE-CONSUMER|APP-JSON|PASS");
}
finally
{
    await app.StopAsync();
}

static JsonNode? Property(JsonObject obj, string property)
{
    foreach (var kvp in obj)
    {
        if (string.Equals(kvp.Key, property, StringComparison.OrdinalIgnoreCase))
            return kvp.Value;
    }
    return null;
}

static string? Value(JsonObject value, string property) =>
    Property(value, property)?.GetValue<string>();

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

public sealed class Article : Entity
{
    public string Title { get; set; } = "";

    [JsonExtensionData]
    public IDictionary<string, JsonElement> Metadata { get; set; } =
        new Dictionary<string, JsonElement>(StringComparer.Ordinal);
}

[Route("api/articles")]
public sealed class ArticlesController : EntityController<Article>;
