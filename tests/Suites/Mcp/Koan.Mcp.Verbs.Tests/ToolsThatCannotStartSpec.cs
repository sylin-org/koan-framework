using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Core.Model;
using Koan.Mcp.CustomTools;
using Koan.Mcp.Options;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Authorization;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Http;
using System.Reflection;
using Xunit;
using Koan.Testing.Shared;

namespace Koan.Mcp.Verbs.Tests;

/// <summary>
/// ARCH-0141: a tool that could not work stops the host at start, with the correction, and never fails a call. These controllers are
/// nested, which MVC does not discover by itself, so each host holds only the one it names.
/// </summary>
public sealed class ToolsThatCannotStartSpec
{
    public sealed class FirstOfOneName : ControllerBase
    {
        [HttpPost("/same/name")]
        [Tool]
        public IActionResult Write() => Ok();
    }

    public sealed class SecondOfOneName : ControllerBase
    {
        [HttpPost("/same/{id}/name")]
        [Tool]
        public IActionResult Write(string id) => Ok(id);
    }

    public sealed class Particled : ControllerBase
    {
        [HttpPost("/same/name")]
        [Tool]
        public IActionResult Write() => Ok();

        [HttpPost("/same/{id}/name")]
        [Tool(particle: "writeAgain")]
        public IActionResult Again(string id) => Ok(id);
    }

    public sealed class NamedLikeAnEntityTool : ControllerBase
    {
        [HttpPost("/x")]
        [Tool(Name = "not.a.good.name")]
        public IActionResult Write() => Ok();
    }

    public sealed class FileTaking : ControllerBase
    {
        [HttpPost("/upload")]
        [Tool]
        public IActionResult Write(IFormFile file) => Ok(file.Length);
    }

    public sealed class ByOneScheme : ControllerBase
    {
        [HttpPost("/schemed")]
        [Tool, Authorize(AuthenticationSchemes = "Elsewhere")]
        public IActionResult Write() => Ok();
    }

    public sealed record Nested(Nested.Inner Deep)
    {
        public sealed record Inner(string? Name);
    }

    public sealed class NestedInQuery : ControllerBase
    {
        [HttpGet("/nested")]
        [Tool]
        public IActionResult Read([FromQuery] Nested filter) => Ok();
    }

    public sealed class BySchemedPolicy : ControllerBase
    {
        [HttpPost("/by-policy")]
        [Tool, Authorize(Policy = "schemed")]
        public IActionResult Write() => Ok();
    }

    public sealed class ByDefaultPolicy : ControllerBase
    {
        [HttpPost("/by-default")]
        [Tool, Authorize]
        public IActionResult Write() => Ok();
    }

    public sealed class AnonymousUnderAScheme : ControllerBase
    {
        [HttpPost("/anonymous")]
        [Tool, AllowAnonymous]
        public IActionResult Write() => Ok();
    }

    public sealed class Unrouted : ControllerBase
    {
        [Tool]
        public IActionResult Write() => Ok();
    }

    private sealed class Only(params Type[] controllers) : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            feature.Controllers.Clear();
            foreach (var controller in controllers) feature.Controllers.Add(controller.GetTypeInfo());
        }
    }

    private static Task Start(params Type[] controllers) => Start(_ => { }, controllers);

    private static async Task Start(Action<IServiceCollection> compose, params Type[] controllers)
    {
        var path = Path.Combine(Path.GetTempPath(), $"koan-verbs-start-{Guid.CreateVersion7():n}.db");
        var host = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:BackgroundServices:Enabled"] = "false",
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={path};Pooling=False",
                ["Koan:Mcp:EnableStdioTransport"] = "false",
            }))
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseEnvironment("Development");
                web.ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddKoanWeb();
                    services.AddControllers().ConfigureApplicationPartManager(manager => manager.FeatureProviders.Add(new Only(controllers)));
                    compose(services);
                });
                web.Configure(_ => { });
            })
            .Build();
        try
        {
            await host.StartAsync(TestContext.Current.CancellationToken);
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            host.Dispose();
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
            {
                try { KoanTestFolder.DeleteDatabase(file); }
                catch (IOException) { }
            }
        }
    }

    [Fact]
    public async Task Two_tools_of_one_name_stop_the_host_and_a_particle_answers_it()
    {
        var stopped = await Assert.ThrowsAsync<InvalidOperationException>(() => Start(typeof(FirstOfOneName), typeof(SecondOfOneName)));
        stopped.Message.Should().Contain("same_name_post").And.Contain("particle");

        await Start(typeof(Particled));
    }

    [Theory]
    [InlineData(typeof(NamedLikeAnEntityTool), "not.a.good.name")]
    [InlineData(typeof(FileTaking), "file")]
    [InlineData(typeof(Unrouted), "attribute route")]
    [InlineData(typeof(ByOneScheme), "Elsewhere")]
    [InlineData(typeof(NestedInQuery), "deep")]
    public async Task A_tool_that_cannot_be_one_stops_the_host_and_says_why(Type controller, string says)
    {
        var stopped = await Assert.ThrowsAnyAsync<Exception>(() => Start(controller));
        stopped.ToString().Should().Contain(says);
    }

    [Fact]
    public async Task A_policy_that_names_a_scheme_stops_the_host_because_a_call_carries_no_credential_for_it()
    {
        void Named(IServiceCollection services) => services.AddAuthorization(options => options.AddPolicy("schemed", policy => policy.AddAuthenticationSchemes("Elsewhere").RequireAuthenticatedUser()));
        void Default(IServiceCollection services) => services.AddAuthorization(options => options.DefaultPolicy = new AuthorizationPolicyBuilder("Elsewhere").RequireAuthenticatedUser().Build());

        (await Assert.ThrowsAsync<InvalidOperationException>(() => Start(Named, typeof(BySchemedPolicy)))).Message.Should().Contain("Elsewhere").And.Contain("[Tool]");
        (await Assert.ThrowsAsync<InvalidOperationException>(() => Start(Default, typeof(ByDefaultPolicy)))).Message.Should().Contain("Elsewhere");
        await Start(Default, typeof(AnonymousUnderAScheme));
    }

    [Fact]
    public async Task A_name_a_client_would_refuse_stops_the_host_whichever_door_made_it()
    {
        void TooLong(IServiceCollection services) => services.PostConfigure<McpServerOptions>(options =>
            options.EntityOverrides[typeof(LongNamedRecord).FullName!] = new McpEntityOverride { Name = new string('a', 70) });

        var stopped = await Assert.ThrowsAsync<InvalidOperationException>(() => Start(TooLong));
        stopped.Message.Should().Contain("at most 64 characters");
    }

    [McpEntity]
    public sealed class LongNamedRecord : Entity;

    public sealed class Memo : Entity;

    /// <summary>Its entity's own tools would answer for it on MCP and never run it as a hook.</summary>
    [Route("/memos/hooked")]
    [Tool]
    public sealed class HookedMemos : EntityController<Memo>, IModelHook<Memo>;

    /// <summary>Its entity's own tools would answer for it on MCP and never judge the gate on its override.</summary>
    [Route("/memos/gated")]
    [Tool]
    public sealed class GatedMemos : EntityController<Memo>
    {
        [Access(remove: "authenticated")]
        public override Task<IActionResult> Delete(string id, CancellationToken ct) => base.Delete(id, ct);
    }

    /// <summary>Declared, its overrides are its tools, so its hook and its gate hold on both doors.</summary>
    [Route("/memos/declared")]
    [Declared]
    [Tool]
    public sealed class DeclaredMemos : EntityController<Memo>, IModelHook<Memo>
    {
        [HttpDelete("{id}")]
        [Access(remove: "authenticated")]
        public override Task<IActionResult> Delete(string id, CancellationToken ct) => base.Delete(id, ct);
    }

    [Theory]
    [InlineData(typeof(HookedMemos), "never run it as a hook")]
    [InlineData(typeof(GatedMemos), "never judge the gate on its override of Delete")]
    public async Task A_tool_controller_whose_entity_tools_would_skip_its_own_rules_stops_the_host_until_it_is_declared(Type controller, string says)
    {
        var stopped = await Assert.ThrowsAnyAsync<Exception>(() => Start(controller));
        stopped.ToString().Should().Contain(says).And.Contain("[Declared]");

        await Start(typeof(DeclaredMemos));
    }

    [Fact]
    public void A_method_with_no_name_stated_is_named_in_words()
    {
        var registry = new McpCustomToolRegistry(Microsoft.Extensions.Logging.Abstractions.NullLogger<McpCustomToolRegistry>.Instance);
        var build = typeof(McpCustomToolRegistry).GetMethod("Build", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var tool = (McpCustomTool)build.Invoke(registry, [typeof(ToolsThatCannotStartSpec).GetMethod(nameof(UnnamedVerb)), new McpToolAttribute()])!;
        tool.Name.Should().Be("unnamed_verb");
    }

    /// <summary>Not an [McpTool], or it would be listed by every host of this assembly.</summary>
    public static string UnnamedVerb() => "";

    /// <summary>Not an [McpTool], or nothing in this assembly could boot: discovery stops the host at this.</summary>
    [Authorize]
    public static string AuthorizedVerb() => "";

    [Fact]
    public void Authorize_on_a_verb_with_no_route_is_refused_because_nothing_would_answer_to_it()
    {
        var registry = new McpCustomToolRegistry(Microsoft.Extensions.Logging.Abstractions.NullLogger<McpCustomToolRegistry>.Instance);
        var build = typeof(McpCustomToolRegistry).GetMethod("Build", BindingFlags.NonPublic | BindingFlags.Instance)!;

        var refused = Assert.Throws<TargetInvocationException>(() => build.Invoke(registry, [typeof(ToolsThatCannotStartSpec).GetMethod(nameof(AuthorizedVerb)), new McpToolAttribute { Name = "authorized" }]));

        refused.InnerException.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain("[Access");
    }
}
