using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Xunit;

namespace Koan.Core.Tests.Naming;

/// <summary>
/// The structural half of the naming law "Koan methods are async by nature": a method that returns a
/// <c>Task</c> or an <c>IAsyncEnumerable</c> keeps its plain name (<c>Save()</c>, <c>Query()</c>, <c>Recover()</c>).
///
/// <para>The law was written down long before it held. Until 2026-12-02 <c>src/</c> declared 395 Koan-owned
/// <c>*Async</c> members, because the suffix compiles, passes review and looks like ordinary .NET. So the check is
/// structural: every <c>*Async</c> name declared in <c>src/</c> must be a member Koan implements or overrides for
/// somebody else's contract, enumerated below with the contract that owns the name.</para>
///
/// <para>The scan reads declarations by name, not by symbol. A Koan-owned member that reuses an allowed name
/// (a new <c>ExecuteAsync</c> that overrides nothing) is not caught here; that remains a review matter.</para>
/// </summary>
public sealed class AsyncSuffixConformanceSpec
{
    /// <summary>
    /// Every <c>*Async</c> name <c>src/</c> may declare, with the external contract that fixes the name. Adding an
    /// entry is right only when the name is not Koan's to choose.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> External =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DisposeAsync"] = "IAsyncDisposable",
            ["InitializeAsync"] = "xUnit IAsyncLifetime",
            ["StartAsync"] = "IHostedService",
            ["StopAsync"] = "IHostedService",
            ["StartingAsync"] = "IHostedLifecycleService",
            ["StartedAsync"] = "IHostedLifecycleService",
            ["StoppingAsync"] = "IHostedLifecycleService",
            ["StoppedAsync"] = "IHostedLifecycleService",
            ["ExecuteAsync"] = "BackgroundService",
            ["CheckHealthAsync"] = "IHealthCheck",
            ["HandleAsync"] = "IAuthorizationMiddlewareResultHandler",
            ["SendAsync"] = "HttpMessageHandler / DelegatingHandler",
            ["ReadAsync"] = "Stream / DbDataReader",
            ["ReadLineAsync"] = "TextReader",
            ["SerializeToStreamAsync"] = "HttpContent",
            ["CreateContentReadStreamAsync"] = "HttpContent",
            ["OpenAsync"] = "DbConnection",
            ["AuthenticateAsync"] = "IAuthenticationService",
            ["ChallengeAsync"] = "IAuthenticationService",
            ["ForbidAsync"] = "IAuthenticationService",
            ["SignInAsync"] = "IAuthenticationService",
            ["SignOutAsync"] = "IAuthenticationService",
            ["HandleAuthenticateAsync"] = "AuthenticationHandler<TOptions>",
            ["HandleChallengeAsync"] = "AuthenticationHandler<TOptions>",
            ["HandleRemoteAuthenticateAsync"] = "RemoteAuthenticationHandler<TOptions>",
            ["HandleRequirementAsync"] = "AuthorizationHandler<TRequirement>",
            ["TransformAsync"] = "IClaimsTransformation",
            ["GetConfigurationAsync"] = "IConfigurationManager<OpenIdConnectConfiguration>",
            ["OnAuthorizationAsync"] = "IAsyncAuthorizationFilter",
            ["OnResourceExecutionAsync"] = "IAsyncResourceFilter",
            ["OnResultExecutionAsync"] = "IAsyncResultFilter",
            ["ExecuteResultAsync"] = "IActionResult",
            ["BindModelAsync"] = "IModelBinder",
            ["CreateValueProviderAsync"] = "IValueProviderFactory",
            ["ReadRequestBodyAsync"] = "InputFormatter",
            ["ApplyAsync"] = "ASP.NET Core IEndpointSelectorPolicy",
            ["GenerateAsync"] = "Microsoft.Extensions.AI IEmbeddingGenerator",
            ["GetResponseAsync"] = "Microsoft.Extensions.AI IChatClient",
            ["GetStreamingResponseAsync"] = "Microsoft.Extensions.AI IChatClient",
            ["ConsumeAsync"] = "AT Protocol OAuth client state store",
            ["StoreAsync"] = "AT Protocol OAuth client state and session stores",
            ["GetAsync"] = "AT Protocol OAuth client session store",
            ["DeleteAsync"] = "AT Protocol OAuth client session store",
            ["GetTxtRecordsAsync"] = "AT Protocol DNS resolver contract",
        };

    // A declaration: optional modifiers, a return type, whitespace, the name, optional type parameters, '('.
    // A call site has '.', '=', 'await' or 'return' before the name and does not match.
    private static readonly Regex Declaration = new(
        @"^\s*(?:(?:public|private|protected|internal|static|async|override|virtual|abstract|sealed|new|partial|extern|unsafe)\s+)*"
        + @"(?!return\b|await\b|throw\b|yield\b|else\b|using\b|var\b|new\b|in\b|is\b|not\b|and\b|or\b|case\b)"
        + @"[A-Za-z_][\w<>\[\],?]*(?:\s*[<,]\s*[\w<>\[\],? ]*>)?\??\s+(?<name>\w+Async)\s*(?:<[^>(]*>)?\s*\(",
        RegexOptions.Compiled);

    [Fact(DisplayName = "no Koan-owned member in src/ carries the Async suffix")]
    public void Every_Async_suffixed_declaration_belongs_to_an_external_contract()
    {
        var found = ScanSource();

        var added = found.Where(pair => !External.ContainsKey(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).ToList();
        var removed = External.Keys.Where(name => !found.ContainsKey(name))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();

        if (added.Count == 0 && removed.Count == 0) return;

        var report = new StringBuilder();
        report.AppendLine("*Async declarations in src/ no longer match the enumerated external contracts.");
        report.AppendLine();

        if (added.Count > 0)
        {
            report.AppendLine("NEW *Async name(s). Koan methods are async by nature and keep their plain name:");
            report.AppendLine("      Task Save(CancellationToken ct = default)      // not SaveAsync");
            report.AppendLine("  If the plain name is taken by a synchronous sibling, the two do different things;");
            report.AppendLine("  name the difference (IsReady / CheckReadiness), not the return type.");
            report.AppendLine("  Only a member that implements or overrides a non-Koan contract keeps the suffix;");
            report.AppendLine("  add it to External in this spec with the contract that owns the name.");
            report.AppendLine();
            foreach (var (name, where) in added) report.AppendLine($"    + {name}  ({where})");
            report.AppendLine();
        }

        if (removed.Count > 0)
        {
            report.AppendLine("NO LONGER DECLARED: delete the entry so the list stays true:");
            foreach (var name in removed) report.AppendLine($"    - {name}  ({External[name]})");
            report.AppendLine();
        }

        report.Append("See CLAUDE.md, Architectural laws.");
        Assert.Fail(report.ToString());
    }

    private static Dictionary<string, string> ScanSource()
    {
        var root = FindRepositoryRoot();
        var source = Path.Combine(root, "src");
        Directory.Exists(source).Should().BeTrue("the scan is meaningless without the source tree");

        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) ||
                relative.Contains("/bin/", StringComparison.Ordinal)) continue;

            var number = 0;
            foreach (var line in File.ReadLines(path))
            {
                number++;
                var match = Declaration.Match(line);
                if (match.Success) found.TryAdd(match.Groups["name"].Value, $"{relative}:{number}");
            }
        }

        return found;
    }

    // [CallerFilePath] is baked at compile time, which is the only reliable anchor: test output is
    // redirected outside the repository, so walking up from the assembly location finds nothing.
    private static string FindRepositoryRoot([CallerFilePath] string sourceFile = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(sourceFile)!, Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Koan.sln"))) return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not locate the Koan repository root.");
    }
}
