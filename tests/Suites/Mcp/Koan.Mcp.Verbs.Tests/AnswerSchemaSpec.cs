using AwesomeAssertions;
using Koan.Web.Attributes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Koan.Mcp.Verbs.Tests;

/// <summary>A card a route answers: what its JSON writes, a member it never writes, and a card it holds of its own kind.</summary>
public sealed record Card(string Title, int Count, IReadOnlyList<string> Tags, [property: JsonIgnore] string Secret, Card? Next = null);

/// <summary>Routes that say what a success answers, and routes that say nothing of it.</summary>
public sealed class AnswersController : ControllerBase
{
    [HttpGet("/answers/declared"), Tool(Name = "answers_declared")]
    [ProducesResponseType<Card>(StatusCodes.Status200OK)]
    public IActionResult Declared() => Ok(new Card("A card", 2, ["one"], "never written"));

    [HttpGet("/answers/returned"), Tool(Name = "answers_returned")]
    public ActionResult<Card> Returned() => new Card("Returned", 1, [], "never written");

    [HttpGet("/answers/listed"), Tool(Name = "answers_listed")]
    public ActionResult<IReadOnlyList<Card>> Listed() => new List<Card>();

    [HttpGet("/answers/unsaid"), Tool(Name = "answers_unsaid")]
    public IActionResult Unsaid() => Ok(new Card("Unsaid", 0, [], ""));
}

/// <summary>A route tool says the shape of what it answers where the route declares it, as the application's JSON writes it, and a
/// success carries that shape as its structured content.</summary>
public sealed class AnswerSchemaSpec(ForumFixture host) : IClassFixture<ForumFixture>
{
    private async Task<JObject?> Output(string tool)
        => (await host.Tools("mara")).Single(item => item["name"]!.Value<string>() == tool)["outputSchema"] as JObject;

    [Theory]
    [InlineData("answers_declared")]
    [InlineData("answers_returned")]
    public async Task A_declared_answer_is_its_schema_by_its_wire_names(string tool)
    {
        var schema = await Output(tool);

        schema.Should().NotBeNull();
        schema!["type"]!.Value<string>().Should().Be("object");
        var properties = (JObject)schema["properties"]!;
        properties.Properties().Select(property => property.Name).Should().BeEquivalentTo(["title", "count", "tags", "next"], "a member the JSON never writes is no member of the answer");
        properties["count"]!["type"]!.Value<string>().Should().Be("integer");
        properties["tags"]!["items"]!["type"]!.Value<string>().Should().Be("string");
        properties["next"]!["$ref"]!.Value<string>().Should().Be("#/$defs/Card", "a type met again is described once");
        schema["required"].Should().BeNull("an answer that leaves out a null still conforms");
    }

    [Theory]
    [InlineData("answers_listed")]
    [InlineData("answers_unsaid")]
    public async Task A_list_or_an_undeclared_answer_has_no_schema(string tool)
        => (await Output(tool)).Should().BeNull();

    [Fact]
    public async Task A_success_carries_its_answer_as_structured_content()
    {
        var result = await host.Call("answers_declared", new JObject(), "mara");

        result["structuredContent"]!["title"]!.Value<string>().Should().Be("A card");
        ((JObject)result["structuredContent"]!).ContainsKey("secret").Should().BeFalse();
    }
}
