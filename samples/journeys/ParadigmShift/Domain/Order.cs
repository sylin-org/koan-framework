using System.ComponentModel.DataAnnotations.Schema;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Mcp;

namespace ParadigmShift.Domain;

/// <summary>
/// An order on the legacy desk. The table, its column names, and its encodings belong to the system that wrote them;
/// the Entity only says how to read them. After a cutover the same class lives in a Koan document store, unchanged.
/// </summary>
[Storage(Name = "legacy_orders", Layout = StorageLayout.Columns)]
[Mcp("A customer order on the legacy order desk", Name = "order")]
[StreamChanges]
public class Order : Entity, IConfiguredEntity
{
    [Column("cust_name")]
    public string Customer { get; set; } = "";

    [Column("cust_email"), Pii(Wire = WirePolicy.Redact)]
    public string? Email { get; set; }

    public long AmountCents { get; set; }

    [Column("rush_flag"), Stored(True = "Y", False = "N")]
    public bool Rush { get; set; }

    [Column("order_date"), Stored(Format = "yyyyMMdd")]
    public DateOnly OrderedOn { get; set; }

    [Column("status_cd"), Stored(EnumForm = StoredEnumForm.Code)]
    public OrderStatus Status { get; set; } = OrderStatus.New;

    public static void Configure() => Order.Lifecycle.States(order => order.Status, states => states
        .Initial(OrderStatus.New)
        .On("approve", OrderStatus.New, OrderStatus.Approved)
        .On("ship", OrderStatus.Approved, OrderStatus.Shipped)
        .On("cancel", [OrderStatus.New, OrderStatus.Approved], OrderStatus.Cancelled));
}

public enum OrderStatus
{
    [StoredValue("N")] New,
    [StoredValue("A")] Approved,
    [StoredValue("S")] Shipped,
    [StoredValue("X")] Cancelled
}
