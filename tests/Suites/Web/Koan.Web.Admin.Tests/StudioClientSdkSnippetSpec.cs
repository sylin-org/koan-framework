using System.Net;
using AwesomeAssertions;
using Xunit;

namespace Koan.Web.Admin.Tests;

public sealed class StudioClientSdkSnippetSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Typed_client_panel_serves_copyable_types_download_vite_proxy_and_watch_snippets()
    {
        await using var host = await AdminWebHost.StartAsync();
        Authenticate(host.Client);

        var htmlResp = await host.Client.GetAsync("/_koan", Ct);
        htmlResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await htmlResp.Content.ReadAsStringAsync(Ct);

        html.Should().Contain("id=\"client-dts-download\"");
        html.Should().Contain("curl -s http://localhost:5000/_koan/client.d.ts -o src/koan-client.d.ts");
        html.Should().Contain("commandfor=\"client-dts-download\"");

        html.Should().Contain("id=\"client-vite-proxy\"");
        html.Should().Contain("commandfor=\"client-vite-proxy\"");
        html.Should().Contain("'/api': 'http://localhost:5000',");
        html.Should().Contain("'/_koan': 'http://localhost:5000',");

        html.Should().Contain("commandfor=\"client-watch-react\"");
        html.Should().Contain("useSyncExternalStore(todos.subscribe, todos.getSnapshot)");
        html.Should().Contain("commandfor=\"client-watch-svelte\"");
        html.Should().Contain("{#each $todos.items as t (t.id)}");
        html.Should().Contain("commandfor=\"client-watch-vue\"");
        html.Should().Contain("onScopeDispose(store.subscribe((s) =&gt; { snap.value = s; }));");

        var jsResp = await host.Client.GetAsync("/_koan/studio/studio.js", Ct);
        jsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var js = await jsResp.Content.ReadAsStringAsync(Ct);

        js.Should().Contain("function renderClientSdkSnippets(dtsUrl)");
        js.Should().Contain("window.location.origin");
        js.Should().Contain("`curl -s ${dtsHref} -o src/koan-client.d.ts`");
        js.Should().Contain("`      '/api': '${origin}',`");
        js.Should().Contain("`      '/_koan': '${origin}',`");
    }

    private static void Authenticate(HttpClient client)
        => client.DefaultRequestHeaders.TryAddWithoutValidation("X-Test-User", "developer");
}
