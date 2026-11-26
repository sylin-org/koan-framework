using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core.Patch;
using Xunit;

namespace Koan.Web.PatchOps.Tests;

public class ExecutionTests
{
    private sealed class DummyEntity : IEntity<string>
    {
        public string Id { get; set; } = "1";
        public string? Name { get; set; }
        public int Count { get; set; }
        public Sub Sub { get; set; } = new();
        public string[] Tags { get; set; } = new[] { "a", "b" };
        public JsonObject Props { get; set; } = new();
    }
    private sealed class Sub
    {
        public string? Note { get; set; }
        public JsonObject Bag { get; set; } = new();
    }

    [Fact]
    public void PatchOpsExecutor_Applies_Replace_And_Remove_With_Id_Guard()
    {
        var e = new DummyEntity { Name = "A", Count = 5, Sub = new Sub { Note = "hi" } };
        var ops = new[]
        {
            new PatchOp("replace", "/name", null, JsonValue.Create("B")),
            new PatchOp("remove", "/sub/note", null, null)
        };
        var payload = new PatchPayload<string>(e.Id, null, null, "ops", ops, new PatchOptions());

        PatchOpsExecutor.Apply<DummyEntity, string>(e, payload);

        e.Name.Should().Be("B");
        e.Sub.Note.Should().BeNull();

        var idOp = new PatchOp("replace", "/id", null, JsonValue.Create("x"));
        var idPayload = payload with { Ops = new[] { idOp } };
        var act = () => PatchOpsExecutor.Apply<DummyEntity, string>(e, idPayload);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void MergePatchApplicator_Removes_And_Replaces()
    {
        var e = new DummyEntity { Name = "A", Count = 5, Sub = new Sub { Note = "hi" } };
        var patch = JsonNode.Parse("{ \"name\": \"B\", \"sub\": { \"note\": null } }")!.AsObject();
        var app = new MergePatchApplicator<DummyEntity>(patch, MergePatchNullPolicy.SetDefault);
        e = app.ApplyToCopy(e);

        e.Name.Should().Be("B");
        e.Sub.Note.Should().BeNull();
    }

    [Fact]
    public void PartialJsonApplicator_Respects_Null_Policy()
    {
        var e = new DummyEntity { Name = "A", Count = 5 };
        var patch = JsonNode.Parse("{ \"name\": null }")!.AsObject();

        // SetNull
        e = new PartialJsonApplicator<DummyEntity>(patch, PartialJsonNullPolicy.SetNull).ApplyToCopy(e);
        e.Name.Should().BeNull();

        // Ignore
        e.Name = "A";
        e = new PartialJsonApplicator<DummyEntity>(patch, PartialJsonNullPolicy.Ignore).ApplyToCopy(e);
        e.Name.Should().Be("A");

        // Reject
        var act = () => new PartialJsonApplicator<DummyEntity>(patch, PartialJsonNullPolicy.Reject).ApplyToCopy(e);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Array_Replacement_For_Partial_And_Merge()
    {
        var e1 = new DummyEntity { Tags = new[] { "x", "y" } };
        var partial = JsonNode.Parse("{ \"tags\": [\"a\", \"b\", \"c\"] }")!.AsObject();
        e1 = new PartialJsonApplicator<DummyEntity>(partial, PartialJsonNullPolicy.SetNull).ApplyToCopy(e1);
        e1.Tags.Should().BeEquivalentTo(new[] { "a", "b", "c" }, opts => opts.WithStrictOrdering());

        var e2 = new DummyEntity { Tags = new[] { "x", "y" } };
        var merge = JsonNode.Parse("{ \"tags\": [\"1\"] }")!.AsObject();
        e2 = new MergePatchApplicator<DummyEntity>(merge, MergePatchNullPolicy.SetDefault).ApplyToCopy(e2);
        e2.Tags.Should().BeEquivalentTo(new[] { "1" }, opts => opts.WithStrictOrdering());
    }

    [Fact]
    public void PatchOpsExecutor_Path_Resolution_Is_CaseInsensitive()
    {
        var e = new DummyEntity { Sub = new Sub { Note = "hi" } };
        var ops = new[]
        {
            new PatchOp("replace", "/SUB/NOTE", null, JsonValue.Create("X"))
        };
        var payload = new PatchPayload<string>(e.Id, null, null, "ops", ops, new PatchOptions());
        PatchOpsExecutor.Apply<DummyEntity, string>(e, payload);
        e.Sub.Note.Should().Be("X");
    }

    [Fact]
    public void PatchOpsExecutor_Creates_Intermediate_Objects()
    {
        var e = new DummyEntity();
        var ops = new[]
        {
            new PatchOp("replace", "/sub/bag/newChild/deeper", null, JsonValue.Create(1))
        };
        var payload = new PatchPayload<string>(e.Id, null, null, "ops", ops, new PatchOptions());
        PatchOpsExecutor.Apply<DummyEntity, string>(e, payload);
        var newChild = e.Sub.Bag["newChild"] as JsonObject;
        newChild.Should().NotBeNull();
        var deeper = newChild!["deeper"];
        deeper.Should().NotBeNull();
        deeper!.GetValue<int>().Should().Be(1);
    }

    [Fact]
    public void PatchOpsExecutor_Handles_Pointer_Escapes()
    {
        var e = new DummyEntity();
        var ops = new[]
        {
            new PatchOp("replace", "/props/a~1b", null, JsonValue.Create("slash")),
            new PatchOp("replace", "/props/a~0b", null, JsonValue.Create("tilde"))
        };
        var payload = new PatchPayload<string>(e.Id, null, null, "ops", ops, new PatchOptions());
        PatchOpsExecutor.Apply<DummyEntity, string>(e, payload);
        var slash = e.Props["a/b"];
        slash.Should().NotBeNull();
        slash!.GetValue<string>().Should().Be("slash");
        var tilde = e.Props["a~b"];
        tilde.Should().NotBeNull();
        tilde!.GetValue<string>().Should().Be("tilde");
    }

    [Fact]
    public void PatchOpsExecutor_Supports_Copy_Move_And_Test()
    {
        var e = new DummyEntity { Name = "A", Sub = new Sub { Note = "n" } };
        var ops = new[]
        {
            new PatchOp("test", "/name", null, JsonValue.Create("A")),
            new PatchOp("copy", "/name", "/sub/note", null),
            new PatchOp("move", "/props/moved", "/sub/note", null)
        };
        var payload = new PatchPayload<string>(e.Id, null, null, "ops", ops, new PatchOptions());

        PatchOpsExecutor.Apply<DummyEntity, string>(e, payload);

        e.Name.Should().Be("n");
        e.Sub.Note.Should().BeNull();
        e.Props["moved"]!.GetValue<string>().Should().Be("n");

        var failTest = payload with { Ops = [new PatchOp("test", "/name", null, JsonValue.Create("wrong"))] };
        var act = () => PatchOpsExecutor.Apply<DummyEntity, string>(e, failTest);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void PatchOpsExecutor_Invalid_Pointer_Throws()
    {
        var e = new DummyEntity { Sub = new Sub { Note = "hi" } };
        var op = new PatchOp("replace", "/sub/note/leaf", null, JsonValue.Create("x"));
        var payload = new PatchPayload<string>(e.Id, null, null, "ops", new[] { op }, new PatchOptions());
        var act = () => PatchOpsExecutor.Apply<DummyEntity, string>(e, payload);
        act.Should().Throw<JsonException>();
    }

    [Fact]
    public void MergePatchApplicator_Null_For_NonNullable_Policy_Enforced()
    {
        var e = new DummyEntity { Count = 7 };
        var patch = JsonNode.Parse("{ \"count\": null }")!.AsObject();
        var act = () => new MergePatchApplicator<DummyEntity>(patch, MergePatchNullPolicy.Reject).ApplyToCopy(e);
        act.Should().Throw<Exception>();
    }

    [Fact]
    public void PatchOpsExecutor_Add_New_Member_On_Object()
    {
        var e = new DummyEntity();
        var add = new PatchOp("add", "/props/newFlag", null, JsonValue.Create(true));
        var payload = new PatchPayload<string>(e.Id, null, null, "ops", new[] { add }, new PatchOptions());
        PatchOpsExecutor.Apply<DummyEntity, string>(e, payload);
        var flag = e.Props["newFlag"];
        flag.Should().NotBeNull();
        flag!.GetValue<bool>().Should().BeTrue();
    }
}
