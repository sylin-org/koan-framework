using System.Text;
using System.Text.Json;
using Koan.Data.Core;
using Koan.Data.Core.Axes;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Web.Hosting;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace AotRelational;

/// <summary>
/// The NativeAOT value-key floor (ARCH-0150, Decision A): every path that once closed a generic over an Entity's key at
/// run time, driven for <see cref="Guid"/> keys in the published binary. A path whose native code ILC did not compile
/// throws (or, where a framework surface reports instead of throwing, reports) here, and the probe answers non-zero, so
/// a missing-native-code regression fails <c>scripts/aot-verify.ps1</c> instead of reaching an application.
/// </summary>
internal static class ValueKeyFloor
{
    private const string HasChildrenWord = "has-children";
    private const string UnresolvedAdapter = "<unresolved>";
    private const string JsonMediaType = "application/json";
    private const string IdField = "id";
    private const string NameField = "name";
    private const string StageField = "stage";
    private const string WordField = "word";
    private const string TransitionWord = "transition";
    private const string WithAllQuery = "with=all";
    private const string PatchedSuffix = "-patched";

    /// <summary>Runs every floor check; answers 0 when all pass, otherwise 1 after naming the first failure.</summary>
    public static async Task<int> Run(IServiceProvider services, string adapter, string marker)
    {
        var failure = await Relationships(marker)
            ?? await Ttl(services, adapter, marker)
            ?? await SoftDelete(marker)
            ?? Axes(services)
            ?? await Http(services, marker);
        if (failure is null) return 0;

        Console.Error.WriteLine($"FAIL: {failure}");
        return 1;
    }

    /// <summary>[Parent] Restrict refuses while a child exists, then Cascade removes the other child with its parent.</summary>
    private static async Task<string?> Relationships(string marker)
    {
        var project = await new AotProject { Id = Guid.CreateVersion7(), Name = marker, Stage = AotStage.Draft }.Save();
        var task = await new AotTask { Id = Guid.CreateVersion7(), ProjectId = project.Id, Title = marker }.Save();
        var comment = await new AotComment { Id = Guid.CreateVersion7(), ProjectId = project.Id, Body = marker }.Save();

        var draft = await AotProject.Where(item => item.Name == marker && item.Stage == AotStage.Draft);
        if (draft.Count != 1 || draft[0].Id != project.Id)
            return $"expected one Draft project named {marker} by query, got {draft.Count}.";

        try
        {
            await project.Remove();
            return "Restrict let a project with a task be removed.";
        }
        catch (Refusal refusal) when (string.Equals(refusal.Reason.Word, HasChildrenWord, StringComparison.Ordinal))
        {
            // The Guid-keyed child's operations answered the Restrict check.
        }

        if (await AotComment.Get(comment.Id) is null)
            return "the Cascade child was removed although Restrict refused the delete.";
        if (!await task.Remove())
            return "the Restrict child could not be removed.";
        if (!await project.Remove())
            return "the project could not be removed once its Restrict child was gone.";
        if (await AotComment.Get(comment.Id) is not null)
            return "Cascade left the Guid-keyed child behind.";

        Console.WriteLine($"parent id={project.Id} restrict=refused cascade=removed");
        return null;
    }

    /// <summary>
    /// The hosted TTL purge (<see cref="TtlPurgeService"/>, one pass driven here instead of waiting for its interval)
    /// reaches the Guid-keyed repository by key erasure and removes an expired row. The service reports a missing-code
    /// failure instead of throwing, so on the floor cell the proof is the row count it removed.
    /// </summary>
    private static async Task<string?> Ttl(IServiceProvider services, string adapter, string marker)
    {
        var now = DateTimeOffset.UtcNow;
        var expired = await new AotSession { Id = Guid.CreateVersion7(), Token = marker, ExpiresAt = now.AddMinutes(-5) }.Save();
        var live = await new AotSession { Id = Guid.CreateVersion7(), Token = marker, ExpiresAt = now.AddHours(1) }.Save();

        var purged = await services.GetRequiredService<TtlPurgeService>().PurgeOnceAsync(CancellationToken.None);
        // The floor cell (SQLite) purges in the store; the call itself is the missing-code hazard on every cell.
        if (Program.IsSqlite(adapter) && purged < 1)
            return $"the TTL purge removed nothing although row {expired.Id} expired.";
        if (await AotSession.Get(live.Id) is null)
            return "the TTL purge removed a row that has not expired.";

        Console.WriteLine($"ttl purged={purged}");
        return null;
    }

    /// <summary>A soft delete hides the Guid-keyed row from reads; the recycle bin still holds it.</summary>
    private static async Task<string?> SoftDelete(string marker)
    {
        var receipt = await new AotReceipt { Id = Guid.CreateVersion7(), Reference = marker, Stage = AotStage.Closed }.Save();
        if (!await receipt.Remove())
            return "the soft delete reported nothing removed.";
        if (await AotReceipt.Get(receipt.Id) is not null)
            return "a soft-deleted row is still visible to an ordinary read.";

        using (AotReceipt.WithDeleted())
        {
            var binned = await AotReceipt.Get(receipt.Id);
            if (binned is null || binned.Stage != AotStage.Closed)
                return "the soft-deleted row did not round-trip through the recycle bin.";
        }

        if (!await receipt.HardDelete())
            return "the soft-deleted row could not be purged.";

        Console.WriteLine($"softdelete id={receipt.Id} hidden=yes purged=yes");
        return null;
    }

    /// <summary>
    /// The boot pre-flight and <c>DataAxis.Explain</c> evaluate the soft-deleted Guid-keyed Entity through its key-erased
    /// scope diagnostics. Both report rather than throw: an entity the runtime cannot evaluate is a leak (pre-flight) or an
    /// unresolved adapter (Explain), and either fails the floor.
    /// </summary>
    private static string? Axes(IServiceProvider services)
    {
        var leaks = DataAxisPreflight.DetectLeaks(services);
        if (leaks.Count > 0)
            return "the data-axis pre-flight reported leaks: " +
                   string.Join("; ", leaks.Select(static leak => $"{leak.Entity.Name} on {leak.Adapter}: {leak.Reason}"));

        var explained = DataAxis.Explain<AotReceipt>(services);
        if (explained.Planes.Count == 0)
            return $"DataAxis.Explain saw no axis on the soft-deleted {nameof(AotReceipt)}: {explained.Summary()}";
        if (explained.Adapter is not { } axisAdapter || string.Equals(axisAdapter.Name, UnresolvedAdapter, StringComparison.Ordinal))
            return $"DataAxis.Explain could not resolve the adapter of {nameof(AotReceipt)}: {explained.Summary()}";
        if (explained.IsLeak)
            return $"DataAxis.Explain reports {nameof(AotReceipt)} as a leak: {explained.Summary()}";

        Console.WriteLine($"axes {explained.Summary()}");
        return null;
    }

    /// <summary>
    /// <c>POST</c> then <c>GET</c> through <see cref="AotProjectsController"/>, answered in process by the whole request
    /// pipeline: the key is generated, serialized, parsed back from the route, and the enum travels by name.
    /// </summary>
    private static async Task<string?> Http(IServiceProvider services, string marker)
    {
        var pipeline = services.GetRequiredService<KoanWebPipeline>();
        var collection = "/" + AotProjectsController.Route;

        var post = new InProcessRequest(HttpMethods.Post, collection)
        {
            Body = Encoding.UTF8.GetBytes($$"""{"{{NameField}}":"{{marker}}","{{StageField}}":"{{nameof(AotStage.Draft)}}"}""")
        };
        post.Headers[HeaderNames.ContentType] = JsonMediaType;
        post.Headers[HeaderNames.Accept] = JsonMediaType;
        var created = await pipeline.Send(post);
        if (created.Status is not (StatusCodes.Status200OK or StatusCodes.Status201Created))
            return $"POST {collection} answered {created.Status}: {Encoding.UTF8.GetString(created.Body.Span)}";

        string? rawId;
        using (var document = JsonDocument.Parse(created.Body))
            rawId = document.RootElement.TryGetProperty(IdField, out var id) ? id.GetString() : null;
        if (!Guid.TryParse(rawId, out var key) || key == Guid.Empty)
            return $"POST {collection} answered no Guid id: {Encoding.UTF8.GetString(created.Body.Span)}";

        var get = new InProcessRequest(HttpMethods.Get, $"{collection}/{key}");
        get.Headers[HeaderNames.Accept] = JsonMediaType;
        var read = await pipeline.Send(get);
        if (read.Status != StatusCodes.Status200OK)
            return $"GET {collection}/{key} answered {read.Status}: {Encoding.UTF8.GetString(read.Body.Span)}";

        using (var document = JsonDocument.Parse(read.Body))
        {
            var root = document.RootElement;
            var name = root.TryGetProperty(NameField, out var n) ? n.GetString() : null;
            var stage = root.TryGetProperty(StageField, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            if (!string.Equals(name, marker, StringComparison.Ordinal) ||
                !string.Equals(stage, nameof(AotStage.Draft), StringComparison.Ordinal))
                return $"GET {collection}/{key} read back name={name} stage={stage}, expected {marker} / {nameof(AotStage.Draft)}.";
        }

        if (await AotProject.Get(key) is not { Stage: AotStage.Draft })
            return "the project posted over HTTP is not readable through the Entity surface.";

        return await Transition(pipeline, collection, key)
            ?? await Expand(pipeline, collection, key, marker)
            ?? await MergePatch(pipeline, collection, key, marker)
            ?? Passed(created.Status, read.Status, key);
    }

    private static string? Passed(int created, int read, Guid key)
    {
        Console.WriteLine($"http post={created} get={read} transition=200/409 with=all patch=merge id={key}");
        return null;
    }

    /// <summary>
    /// <c>POST /{id}/activate</c> moves the project from <see cref="AotStage.Draft"/> to <see cref="AotStage.Active"/>
    /// (200 OK); repeating the transition refuses with 409 <c>transition</c>.
    /// </summary>
    private static async Task<string?> Transition(KoanWebPipeline pipeline, string collection, Guid key)
    {
        var address = $"{collection}/{key}/{AotProject.ActivateVerb}";
        var first = new InProcessRequest(HttpMethods.Post, address);
        first.Headers[HeaderNames.Accept] = JsonMediaType;
        var activated = await pipeline.Send(first);
        var activatedBody = Encoding.UTF8.GetString(activated.Body.Span);
        if (activated.Status != StatusCodes.Status200OK)
            return $"POST {address} answered {activated.Status}: {activatedBody}";

        using (var document = JsonDocument.Parse(activated.Body))
        {
            var stage = document.RootElement.TryGetProperty(StageField, out var s) && s.ValueKind == JsonValueKind.String
                ? s.GetString()
                : null;
            if (!string.Equals(stage, nameof(AotStage.Active), StringComparison.Ordinal))
                return $"POST {address} answered stage={stage}, expected {nameof(AotStage.Active)}.";
        }

        if (await AotProject.Get(key) is not { Stage: AotStage.Active })
            return $"POST {address} did not store stage {nameof(AotStage.Active)}.";

        var second = new InProcessRequest(HttpMethods.Post, address);
        second.Headers[HeaderNames.Accept] = JsonMediaType;
        var repeated = await pipeline.Send(second);
        var repeatedBody = Encoding.UTF8.GetString(repeated.Body.Span);
        if (repeated.Status != StatusCodes.Status409Conflict)
            return $"second POST {address} answered {repeated.Status}, expected 409: {repeatedBody}";

        using (var document = JsonDocument.Parse(repeated.Body))
        {
            var word = document.RootElement.TryGetProperty(WordField, out var w) && w.ValueKind == JsonValueKind.String
                ? w.GetString()
                : null;
            if (!string.Equals(word, TransitionWord, StringComparison.Ordinal))
                return $"second POST {address} answered word={word}, expected {TransitionWord}: {repeatedBody}";
        }

        return null;
    }

    /// <summary>
    /// <c>GET /{id}?with=all</c> embeds the project's Guid-keyed children: the governed relationship expander resolves the
    /// children by key erasure (ARCH-0150).
    /// </summary>
    private static async Task<string?> Expand(KoanWebPipeline pipeline, string collection, Guid key, string marker)
    {
        var task = await new AotTask { Id = Guid.CreateVersion7(), ProjectId = key, Title = marker }.Save();
        var comment = await new AotComment { Id = Guid.CreateVersion7(), ProjectId = key, Body = marker }.Save();

        var address = $"{collection}/{key}?{WithAllQuery}";
        var get = new InProcessRequest(HttpMethods.Get, address);
        get.Headers[HeaderNames.Accept] = JsonMediaType;
        var expanded = await pipeline.Send(get);
        var body = Encoding.UTF8.GetString(expanded.Body.Span);
        if (expanded.Status != StatusCodes.Status200OK)
            return $"GET {address} answered {expanded.Status}: {body}";
        if (!body.Contains(task.Id.ToString(), StringComparison.OrdinalIgnoreCase) ||
            !body.Contains(comment.Id.ToString(), StringComparison.OrdinalIgnoreCase))
            return $"GET {address} did not embed the Guid-keyed task {task.Id} and comment {comment.Id}: {body}";
        return null;
    }

    /// <summary>A JSON merge patch (RFC 7386) of <c>name</c> parses the Guid route key and replaces the stored row.</summary>
    private static async Task<string?> MergePatch(KoanWebPipeline pipeline, string collection, Guid key, string marker)
    {
        var address = $"{collection}/{key}";
        var renamed = marker + PatchedSuffix;
        var patch = new InProcessRequest(HttpMethods.Patch, address)
        {
            Body = Encoding.UTF8.GetBytes($$"""{"{{NameField}}":"{{renamed}}"}""")
        };
        patch.Headers[HeaderNames.ContentType] = KoanWebConstants.ContentTypes.ApplicationMergePatch;
        patch.Headers[HeaderNames.Accept] = JsonMediaType;
        var patched = await pipeline.Send(patch);
        if (patched.Status != StatusCodes.Status200OK)
            return $"PATCH {address} answered {patched.Status}: {Encoding.UTF8.GetString(patched.Body.Span)}";
        if (await AotProject.Get(key) is not { } stored || !string.Equals(stored.Name, renamed, StringComparison.Ordinal))
            return $"PATCH {address} did not store name {renamed}.";
        return null;
    }
}
