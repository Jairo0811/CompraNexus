using System.ComponentModel.DataAnnotations;

namespace CompraNexus.Api.Contracts;

public sealed class PurchaseOrderInput
{
    [Required, StringLength(40)] public string Number { get; set; } = "";
    public DateOnly OrderDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    [Required, RegularExpression("Borrador|Aprobada|Anulada")] public string Status { get; set; } = "Borrador";
    [Range(1, int.MaxValue)] public int DepartmentId { get; set; }
    [Range(1, int.MaxValue)] public int EmployeeId { get; set; }
    [Range(1, int.MaxValue)] public int SupplierId { get; set; }
    [MinLength(1)] public List<PurchaseOrderLineInput> Lines { get; set; } = [];
}

public sealed class PurchaseOrderLineInput
{
    [Range(1, int.MaxValue)] public int ArticleId { get; set; }
    [Range(1, 1_000_000)] public int Quantity { get; set; }
    [Range(typeof(decimal), "0.01", "99999999.99", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)]
    public decimal UnitCost { get; set; }
}

public sealed record PurchaseOrderLineView(
    int Id,
    int ArticleId,
    string Article,
    int UnitMeasureId,
    string UnitMeasure,
    int InventoryTypeId,
    string InventoryTypeName,
    int CurrentArticleStock,
    int Quantity,
    decimal UnitCost);

public sealed record PurchaseOrderView(
    int Id,
    string Number,
    DateOnly OrderDate,
    string Status,
    int DepartmentId,
    string Department,
    int EmployeeId,
    string Employee,
    int SupplierId,
    string Supplier,
    decimal Total,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ApprovedAtUtc,
    DateTimeOffset? ReceivedAtUtc,
    DateTimeOffset? AccountedAtUtc,
    DateTimeOffset? CancelledAtUtc,
    string? AccountingStatus,
    int? ExternalEntryNumber,
    List<PurchaseOrderLineView> Lines);

public sealed record StockAdjustmentItem(
    int ArticleId,
    string ArticleDescription,
    int PreviousStock,
    int QuantityReceived,
    int NewStock);

public sealed record ReceiveOrderResult(
    int PurchaseOrderId,
    string Number,
    string Status,
    DateTimeOffset ReceivedAtUtc,
    List<StockAdjustmentItem> StockAdjustments);

public sealed record DashboardCounts(
    int Departments,
    int Articles,
    int Suppliers,
    int Orders,
    int ReceivedOrders,
    int AccountedOrders,
    int PendingAccountingBatches);
