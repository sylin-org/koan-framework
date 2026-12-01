using Microsoft.Data.Sqlite;

namespace ParadigmShift.Legacy;

/// <summary>
/// Stands in for the other system: the old order-entry program that created legacy_orders and wrote its rows in its own
/// form (snake_case names, 'Y'/'N' flags, yyyyMMdd text dates, one-letter status codes). This is raw SQL on purpose:
/// Koan never creates or alters this table. It runs only while the table does not exist yet.
/// </summary>
public static class LegacyOrderSystem
{
    /// <summary>
    /// Installs legacy_orders in the database <paramref name="connectionString"/> names. A relative Data Source resolves
    /// against <paramref name="contentRoot"/>, the same anchor Koan's SQLite connector uses, so both open one file.
    /// </summary>
    public static async Task Install(string connectionString, string contentRoot, CancellationToken ct = default)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (!Path.IsPathRooted(builder.DataSource))
            builder.DataSource = Path.GetFullPath(Path.Combine(contentRoot, builder.DataSource));
        var directory = Path.GetDirectoryName(builder.DataSource);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        await using var connection = new SqliteConnection(builder.ToString());
        await connection.OpenAsync(ct);

        await using var probe = connection.CreateCommand();
        probe.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'legacy_orders'";
        if ((long)(await probe.ExecuteScalarAsync(ct))! > 0) return;

        await using var install = connection.CreateCommand();
        install.CommandText = """
            CREATE TABLE legacy_orders (
              order_no     VARCHAR(12)  NOT NULL PRIMARY KEY,
              cust_name    VARCHAR(80)  NOT NULL,
              cust_email   VARCHAR(120) NULL,
              amount_cents INTEGER      NOT NULL,
              rush_flag    CHAR(1)      NOT NULL DEFAULT 'N',
              order_date   CHAR(8)      NOT NULL,
              status_cd    CHAR(1)      NOT NULL DEFAULT 'N');
            INSERT INTO legacy_orders VALUES ('SO-1001', 'Harbor Bakery',        'orders@harbor-bakery.example', 12950,  'N', '20241104', 'N');
            INSERT INTO legacy_orders VALUES ('SO-1002', 'Juniper Tools',        'buyer@juniper-tools.example',  48800,  'Y', '20241105', 'N');
            INSERT INTO legacy_orders VALUES ('SO-1003', 'Atlas Freight',        'ap@atlas-freight.example',     230000, 'N', '20241028', 'S');
            INSERT INTO legacy_orders VALUES ('SO-1004', 'Moss and Pine Florist', 'hello@mossandpine.example',   7400,   'Y', '20241106', 'A');
            """;
        await install.ExecuteNonQueryAsync(ct);
    }
}
