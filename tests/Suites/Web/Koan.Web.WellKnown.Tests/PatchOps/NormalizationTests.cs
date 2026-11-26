using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Abstractions.Instructions;
using Xunit;

namespace Koan.Web.PatchOps.Tests;

public class NormalizationTests
{
    private sealed class DummyEntity : Koan.Data.Abstractions.IEntity<string>
    {
        public string Id { get; set; } = "a";
        public string? Name { get; set; }
        public int Count { get; set; }
        public string? Bio { get; set; }
    }

    // Local normalizer replicating controller semantics without reflection
    private static PatchPayload<string> NormalizeFromJsonPatch(string id, JsonArray doc)
    {
        var ops = doc.Select(node =>
        {
            var obj = node!.AsObject();
            return new PatchOp(
                obj["op"]!.GetValue<string>(),
                obj["path"]!.GetValue<string>(),
                obj["from"]?.GetValue<string>(),
                obj["value"]?.DeepClone());
        }).ToList();
        return new PatchPayload<string>(id, null, null, "json-patch", ops, new PatchOptions());
    }

    private static PatchPayload<string> NormalizeFromMergePatch(string id, JsonNode body)
        => NormalizeObjectToOps(id, body, kindHint: "merge-patch", mergeSemantics: true);

    private static PatchPayload<string> NormalizeFromPartialJson(string id, JsonNode body)
        => NormalizeObjectToOps(id, body, kindHint: "partial-json", mergeSemantics: false);

    private static PatchPayload<string> NormalizeObjectToOps(string id, JsonNode? body, string kindHint, bool mergeSemantics)
    {
        var ops = new List<PatchOp>();
        void Walk(JsonNode? token, string basePath)
        {
            if (token is JsonObject obj)
            {
                foreach (var p in obj)
                {
                    var path = basePath + "/" + p.Key;
                    if (p.Value is JsonObject)
                    {
                        Walk(p.Value, path);
                    }
                    else if (p.Value is null)
                    {
                        if (mergeSemantics)
                            ops.Add(new PatchOp("remove", path, null, null));
                        else
                            ops.Add(new PatchOp("replace", path, null, null));
                    }
                    else
                    {
                        ops.Add(new PatchOp("replace", path, null, p.Value.DeepClone()));
                    }
                }
            }
            else
            {
                // primitives/arrays at root -> replace entire document path
                ops.Add(new PatchOp("replace", basePath, null, token?.DeepClone()));
            }
        }

        Walk(body, "");
        // Ensure pointers start at root ('/prop')
        ops = ops.Select(o => o with { Path = o.Path.StartsWith('/') ? o.Path : "/" + o.Path.TrimStart('/') }).ToList();
        return new PatchPayload<string>(id, null, null, kindHint, ops, new PatchOptions());
    }

    [Fact]
    public void JsonPatch_Normalizes_OneToOne()
    {
        var doc = JsonNode.Parse("""
        [
            { "op": "replace", "path": "/name", "value": "Leo" },
            { "op": "remove", "path": "/bio" }
        ]
        """)!.AsArray();
        var payload = NormalizeFromJsonPatch("x", doc);
        payload.Ops.Should().HaveCount(2);
        payload.Ops[0].Op.Should().Be("replace");
        payload.Ops[0].Path.Should().Be("/name");
        payload.Ops[1].Op.Should().Be("remove");
        payload.Ops[1].Path.Should().Be("/bio");
    }

    [Fact]
    public void MergePatch_Normalizes_RemoveAndReplace()
    {
        var body = JsonNode.Parse("{ \"name\": \"Leo\", \"bio\": null }")!.AsObject();
        var payload = NormalizeFromMergePatch("x", body);
        payload.Ops.Should().HaveCount(2);
        payload.Ops[0].Op.Should().Be("replace");
        payload.Ops[0].Path.Should().Be("/name");
        payload.Ops[0].Value.Should().NotBeNull();
        payload.Ops[0].Value!.GetValueKind().Should().Be(JsonValueKind.String);
        payload.Ops[0].Value!.GetValue<string>().Should().Be("Leo");
        payload.Ops[1].Op.Should().Be("remove");
        payload.Ops[1].Path.Should().Be("/bio");
        payload.Ops[1].Value.Should().BeNull();
    }

    [Fact]
    public void PartialJson_Normalizes_ReplaceAndNullReplace()
    {
        var body = JsonNode.Parse("{ \"name\": \"Leo\", \"bio\": null }")!.AsObject();
        var payload = NormalizeFromPartialJson("x", body);
        payload.Ops.Should().HaveCount(2);
        payload.Ops[0].Op.Should().Be("replace");
        payload.Ops[0].Path.Should().Be("/name");
        payload.Ops[1].Op.Should().Be("replace");
        payload.Ops[1].Path.Should().Be("/bio");
    }
}
