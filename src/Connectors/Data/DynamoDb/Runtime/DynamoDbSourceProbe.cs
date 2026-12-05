using System.Net;
using System.Net.Sockets;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Koan.Aws.Shared;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// DynamoDB source probe: issues one signed <c>ListTables</c> (limit 1) request bounded strictly by the token it is
/// given, classifying connectivity, timeout, and SigV4 authentication outcomes without leaking credentials.
/// </summary>
internal sealed class DynamoDbSourceProbe(AwsRoute connection) : IAdapterProbe
{
    private const string Correction =
        "Check the DynamoDB endpoint, region, credentials, and CA certificate path, or start the AWS Emulator.";

    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        => ProbeConnection(connection, ct);

    internal static async ValueTask<ProbeResult> ProbeConnection(AwsRoute connection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        try
        {
            using var entry = DynamoDbClients.Open(connection, forProbe: true);
            await entry.Client.ListTablesAsync(new ListTablesRequest { Limit = 1 }, ct).ConfigureAwait(false);
            return ProbeResult.Reached($"DynamoDB endpoint '{connection.Placement}' answered ListTables.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"DynamoDB endpoint '{connection.Placement}' did not answer before the timeout.",
                Correction);
        }
        catch (AmazonServiceException error)
        {
            var reason = ClassifyServiceError(error);
            var code = string.IsNullOrWhiteSpace(error.ErrorCode) ? error.GetType().Name : error.ErrorCode;
            return ProbeResult.Failed(
                reason,
                $"DynamoDB endpoint '{connection.Placement}' rejected the signed probe ({code}).",
                Correction);
        }
        catch (Exception error) when (error is AmazonClientException or HttpRequestException or SocketException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"DynamoDB endpoint '{connection.Placement}' could not be reached ({error.GetType().Name}).",
                Correction);
        }
    }

    private static AdapterReason ClassifyServiceError(AmazonServiceException error)
    {
        if (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ||
            error.ErrorCode is "UnrecognizedClientException"
                or "InvalidSignatureException"
                or "ExpiredTokenException"
                or "IncompleteSignature"
                or "MissingAuthenticationTokenException"
                or "AccessDeniedException")
            return AdapterReason.Unauthenticated;

        return AdapterReason.Unreachable;
    }
}
