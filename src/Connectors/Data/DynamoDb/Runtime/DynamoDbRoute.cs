using Koan.Aws.Shared;
using Koan.Data.Abstractions.Sources;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// One resolved source: where DynamoDB is (<see cref="Connection"/>), where that answer came from
/// (<see cref="Origin"/>, one of <see cref="Infrastructure.Constants.Origins"/>), the table prefix that places
/// this source's tables, the scan bound, and the source policy.
/// </summary>
internal sealed record DynamoDbRoute(
    string Source,
    AwsRoute Connection,
    string Origin,
    string TablePrefix,
    int MaxScanItems,
    DataSourcePlan Policy);
