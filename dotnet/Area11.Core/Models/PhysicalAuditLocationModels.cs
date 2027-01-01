using System.Globalization;

namespace Area11.Core.Models;

/// <summary>Complete owner draft for row, column and bin display names in one cabinet.</summary>
public sealed class PhysicalAuditLocationNameInput
{
    public int CabinetId { get; set; }
    public IReadOnlyList<PhysicalAuditDimension> Rows { get; set; } = new List<PhysicalAuditDimension>();
    public IReadOnlyList<PhysicalAuditDimension> Columns { get; set; } = new List<PhysicalAuditDimension>();
    public IReadOnlyList<PhysicalAuditBin> Bins { get; set; } = new List<PhysicalAuditBin>();
    public string? Reason { get; set; }
    public string? DocumentReference { get; set; }
}

/// <summary>Append-only evidence for a rename or a quantity/location event.</summary>
public sealed class PhysicalAuditLocationHistory
{
    public int Id { get; set; }
    public int BinId { get; set; }
    public int CabinetId { get; set; }
    public string Operation { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public int EntityId { get; set; }
    public int RowNumber { get; set; }
    public int ColumnNumber { get; set; }
    public string? OldCustomName { get; set; }
    public string? NewCustomName { get; set; }
    public string OldLabel { get; set; } = string.Empty;
    public string NewLabel { get; set; } = string.Empty;
    public string OldFullLabel { get; set; } = string.Empty;
    public string NewFullLabel { get; set; } = string.Empty;
    public int? ProductId { get; set; }
    public int? BatchId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string BatchNo { get; set; } = string.Empty;
    public double? QuantityBase { get; set; }
    public string QuantityLabel => QuantityBase is null
        ? "—"
        : QuantityBase.Value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);
    public string BinLabel => !string.IsNullOrWhiteSpace(NewFullLabel) ? NewFullLabel : OldFullLabel;
    public int? SourceBinId { get; set; }
    public int? DestinationBinId { get; set; }
    public string? SourceLabel { get; set; }
    public string? DestinationLabel { get; set; }
    public int ActorId { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string DocumentReference { get; set; } = string.Empty;
    public string ChangedAt { get; set; } = string.Empty;
}
