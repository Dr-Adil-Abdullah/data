namespace Area11.Core.Models;

/// <summary>The independent stock filters offered by the product catalogue screen.</summary>
public enum ProductCatalogFilter
{
    AllProducts = 0,
    InStock = 1,
    OutOfStock = 2,
    LowStock = 3,
    NearExpiry = 4,
    Expired = 5,
    UnassignedLocation = 6,
    NeverSold = 7,
    ClosedProducts = 8
}

/// <summary>The field chosen first in the catalogue sort control.</summary>
public enum ProductSortField
{
    Name = 0,
    DateAdded = 1,
    RetailPrice = 2,
    MarginPercent = 3,
    StockQuantity = 4,
    ExpiryDate = 5,
    LastSoldDate = 6,
    LastPurchaseDate = 7,
    TotalSoldQuantity = 8
}

public enum ProductSortDirection
{
    Ascending = 0,
    Descending = 1
}

/// <summary>
/// A batch's live quantity split between its physical bins and Unassigned. This is deliberately
/// separate from physical_audit_locations, whose rows belong to an audit count book.
/// </summary>
public sealed class StockLocationBatch
{
    public int BatchId { get; set; }
    public int ProductId { get; set; }
    public string BatchNo { get; set; } = string.Empty;
    public string? ExpiryDate { get; set; }
    public double TotalQtyBase { get; set; }
    public double AssignedQtyBase { get; set; }
    public double UnassignedQtyBase => TotalQtyBase - AssignedQtyBase;
    public string QuantityLabel => $"{TotalQtyBase:0.###}";
    public string UnassignedLabel => $"{UnassignedQtyBase:0.###}";
}

public sealed class StockLocationCabinet
{
    public int CabinetId { get; set; }
    public string CabinetName { get; set; } = string.Empty;
    public string Label => CabinetName;
}

public sealed class StockLocationBin
{
    /// <summary>Persisted bin id; zero denotes a blank active cabinet cell to prepare on first write.</summary>
    public int BinId { get; set; }
    public int CabinetId { get; set; }
    public string CabinetName { get; set; } = string.Empty;
    public int RowNumber { get; set; }
    public int ColumnNumber { get; set; }
    public string? RowName { get; set; }
    public string? ColumnName { get; set; }
    public string? BinCustomName { get; set; }
    public string NameOrder { get; set; } = PhysicalAuditLocationLabels.ColumnFirst;
    public string BinLabel => PhysicalAuditLocationLabels.Build(
        RowNumber, ColumnNumber, RowName, ColumnName, BinCustomName, NameOrder);
    public string FullLabel => CabinetName + " > " + BinLabel;
}

public sealed class StockLocationAssignment
{
    public int AssignmentId { get; set; }
    public int BatchId { get; set; }
    public int BinId { get; set; }
    public string BatchNo { get; set; } = string.Empty;
    public string CabinetName { get; set; } = string.Empty;
    public int RowNumber { get; set; }
    public int ColumnNumber { get; set; }
    public string? RowName { get; set; }
    public string? ColumnName { get; set; }
    public string? BinCustomName { get; set; }
    public string NameOrder { get; set; } = PhysicalAuditLocationLabels.ColumnFirst;
    public double QtyBase { get; set; }
    public string? Note { get; set; }
    public string BinLabel => PhysicalAuditLocationLabels.Build(
        RowNumber, ColumnNumber, RowName, ColumnName, BinCustomName, NameOrder);
    public string LocationLabel => CabinetName + " > " + BinLabel;
    public string QuantityLabel => $"{QtyBase:0.###}";
}

public sealed class StockLocationProduct
{
    public int ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string BaseUnit { get; set; } = "unit";
    public List<StockLocationBatch> Batches { get; set; } = new();
    public List<StockLocationBin> Bins { get; set; } = new();
    public List<StockLocationAssignment> Assignments { get; set; } = new();
    public double TotalStockBase => Batches.Sum(batch => batch.TotalQtyBase);
    public double AssignedStockBase => Batches.Sum(batch => batch.AssignedQtyBase);
    public double UnassignedStockBase => TotalStockBase - AssignedStockBase;
    public string TotalStockLabel => $"{TotalStockBase:0.###} {BaseUnit}";
    public string UnassignedStockLabel => $"{UnassignedStockBase:0.###} {BaseUnit}";
}

public sealed class StockLocationTransferInput
{
    public int BatchId { get; set; }
    /// <summary>Zero means Unassigned; a positive value means the source physical bin.</summary>
    public int SourceBinId { get; set; }
    public int TargetBinId { get; set; }
    public double QuantityBase { get; set; }
    public string? Note { get; set; }
}
