using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Koan.Testing.Containers;

namespace Koan.Web.AdapterSurface.TestKit.Containers;

public sealed class CouchbaseContainerHelper : KoanWebContainerHelper<CouchbaseFixture>
{
    public string ManagementUrl => Fixture.ManagementUrl;
    public string Bucket => Fixture.Bucket;
    public string Username => Fixture.AdminUser;
    public string Password => Fixture.AdminPassword;

    /// <summary>
    /// Empties every collection the store has issued in the bucket. The store, not this helper, names a collection
    /// (naming style, partition scope, issued variant), so the names come from the cluster's own keyspace catalog
    /// instead of a literal list. Rows are deleted rather than the bucket flushed: a flush rolls the primary index
    /// back and breaks every later N1QL query. Only a collection dropped between listing and delete is tolerated;
    /// any other failure surfaces.
    /// </summary>
    public async Task Reset()
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(ManagementUrl)) return;

        using var client = new HttpClient();
        var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Username}:{Password}"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", auth);

        var keyspaces = await Query(client,
            "SELECT RAW k.`scope` || \".\" || k.`name` FROM system:keyspaces AS k " +
            $"WHERE k.`namespace` = \"default\" AND k.`bucket` = \"{Bucket}\" AND k.`scope` != \"_system\"",
            tolerateMissing: false).ConfigureAwait(false);

        foreach (var keyspace in keyspaces)
        {
            var dot = keyspace.IndexOf('.', StringComparison.Ordinal);
            var scope = keyspace[..dot];
            var collection = keyspace[(dot + 1)..];
            await Query(client, $"DELETE FROM `{Bucket}`.`{scope}`.`{collection}`", tolerateMissing: true)
                .ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<string>> Query(HttpClient client, string statement, bool tolerateMissing)
    {
        using var payload = new StringContent(
            JsonSerializer.Serialize(new { statement, scan_consistency = "request_plus" }),
            Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"{Fixture.QueryUrl}/query/service", payload).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (root.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0)
        {
            // 12003 keyspace not found, 12021 scope not found: the collection was dropped after it was listed.
            var missing = errors.EnumerateArray().All(static error =>
                error.TryGetProperty("code", out var code) && code.GetInt32() is 12003 or 12021);
            if (tolerateMissing && missing) return [];
            throw new InvalidOperationException($"Couchbase reset query failed: {statement}: {errors.GetRawText()}");
        }
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Couchbase reset query failed ({(int)response.StatusCode}): {statement}: {text}");
        return root.TryGetProperty("results", out var results)
            ? results.EnumerateArray().Select(static item => item.GetString() ?? string.Empty).ToArray()
            : [];
    }
}
