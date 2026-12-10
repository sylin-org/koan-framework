using Koan.Core.Http;
using Koan.Data.Connector.CouchDb.Runtime;

namespace Koan.Data.Connector.CouchDb.Tests.Specs;

/// <summary>
/// A document id lands in a URL path. Ids that collapse the path or name CouchDB's system documents are refused
/// before any request leaves the process.
/// </summary>
public sealed class CouchDbDocumentIdSpec
{
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/../..")]
    [InlineData("_design/views")]
    [InlineData("_local/checkpoint")]
    [InlineData("_users")]
    public async Task An_id_that_is_not_a_document_id_is_refused_before_any_request(string id)
    {
        // The route is unreachable: an unvalidated id would surface as a connection failure, not an ArgumentException.
        using var http = AdapterHttp.Create(CouchDbClient.HttpProfile, new Uri("http://127.0.0.1:1/"), null, TimeProvider.System);
        var client = new CouchDbClient(() => http, null, () => null);
        var ct = TestContext.Current.CancellationToken;

        await FluentActions.Awaiting(() => client.Get("db", id, ct)).Should().ThrowAsync<ArgumentException>().WithMessage("*document id*");
        await FluentActions.Awaiting(() => client.Delete("db", id, "1-a", ct)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => client.Put("db", id, new(), null, ct)).Should().ThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("a.b")]
    [InlineData("tenant/order-1")]
    [InlineData("0194f2c0-1111-7000-8000-000000000001")]
    public void An_ordinary_id_is_accepted(string id)
        => FluentActions.Invoking(() => CouchDbClient.RequireDocumentId(id)).Should().NotThrow();
}
