using Area11.Core.Utils;
using Area11.Core.Data;
using Area11.Core.Models;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace Area11.Core.Services;

/// <summary>
/// Owner-only live batch-to-bin allocation. Current rows are physical_audit_locations with
/// active=1; inactive rows retain their old assigned quantity as evidence. Unassigned is the
/// part of a batch not present in those current rows. Total Stock and the stock ledger are not
/// changed by a relocation.
/// </summary>
public sealed class StockLocationService
{
    private const double QuantityTolerance = 0.0005d;
    private readonly Database _db;
    private readonly AuditService _audit;
    private readonly PermissionService _permissions;
    private readonly LogService _log;
    private readonly SettingsService _settings;

    public StockLocationService(Database db, AuditService audit, PermissionService permissions, LogService log,
        SettingsService? settings = null)
    {
        _db = db;
        _audit = audit;
        _permissions = permissions;
        _log = log;
        _settings = settings ?? new SettingsService(db, audit, log, permissions);
    }

    private sealed class LocationRow
    {
        public int LocationId { get; set; }
        public bool Active { get; set; }
        public double QtyBase { get; set; }
    }

    public ServiceResult<StockLocationProduct> Get(User? user, int productId)
    {
        try
        {
            return _db.Snapshot(connection =>
            {
                SnapshotReadAccess.Require(_db, connection, _permissions, user, Modules.Products);
                var product = _db.QuerySingle<StockLocationProduct>(connection, @"
SELECT id AS ProductId, name AS ProductName, base_unit AS BaseUnit
FROM products WHERE id=@productId;", new { productId });
                if (product is null) throw new ValidationException("That product no longer exists.");
                product.Batches = _db.Query<StockLocationBatch>(connection, @"
SELECT b.id AS BatchId,b.product_id AS ProductId,b.batch_no AS BatchNo,b.expiry_date AS ExpiryDate,
       b.qty_base AS TotalQtyBase,
       COALESCE((SELECT SUM(l.assigned_qty_base) FROM physical_audit_locations l
                 WHERE l.batch_id=b.id AND l.active=1),0) AS AssignedQtyBase
FROM batches b WHERE b.product_id=@productId AND b.active=1
ORDER BY b.expiry_date,b.id;", new { productId });
                product.Bins = ReadBins(connection);
                product.Assignments = _db.Query<StockLocationAssignment>(connection, @"
SELECT l.id AS AssignmentId,l.batch_id AS BatchId,l.bin_id AS BinId,b.batch_no AS BatchNo,
       c.name AS CabinetName,r.row_number AS RowNumber,col.column_number AS ColumnNumber,
       r.custom_name AS RowName,col.custom_name AS ColumnName,bin.custom_name AS BinCustomName,
       l.assigned_qty_base AS QtyBase,l.note AS Note
FROM physical_audit_locations l
JOIN batches b ON b.id=l.batch_id
JOIN physical_audit_bins bin ON bin.id=l.bin_id
JOIN physical_audit_cabinets c ON c.id=bin.cabinet_id AND c.active=1
JOIN physical_audit_rows r ON r.id=bin.row_id AND r.active=1
JOIN physical_audit_columns col ON col.id=bin.column_id AND col.active=1
WHERE b.product_id=@productId AND b.active=1 AND l.active=1
ORDER BY c.sort_order,c.name,r.row_number,col.column_number,b.batch_no;", new { productId });
                foreach (var assignment in product.Assignments) assignment.NameOrder = NameOrder();
                return ServiceResult<StockLocationProduct>.Success(product);
            });
        }
        catch (ValidationException exception)
        {
            return ServiceResult<StockLocationProduct>.Fail(exception.Message);
        }
        catch (Exception exception)
        {
            _log.Error("The product location book could not be read.", exception);
            return ServiceResult<StockLocationProduct>.Fail("The product locations could not be loaded.");
        }
    }

    public ServiceResult Transfer(User? user, StockLocationTransferInput? input)
    {
        try
        {
            return _db.Tx<ServiceResult>(connection =>
            {
                _db.RequireWriteTransaction(connection);
                var actor = SnapshotReadAccess.Require(_db, connection, _permissions, user, Modules.Products);
                if (!actor.IsOwner) throw new ValidationException("Only the owner can assign or transfer product locations.");
                if (input is null) throw new ValidationException("Choose a batch, source and destination first.");
                if (input.BatchId <= 0) throw new ValidationException("Choose an existing batch.");
                if (input.TargetBinId <= 0) throw new ValidationException("Choose a Cabinet and Bin.");
                if (input.SourceBinId < 0) throw new ValidationException("The source location is invalid.");
                if (input.SourceBinId == input.TargetBinId)
                    throw new ValidationException("Choose a different source and destination.");
                if (!double.IsFinite(input.QuantityBase) || input.QuantityBase <= QuantityTolerance)
                    throw new ValidationException("Quantity must be greater than zero.");

                var batch = _db.QuerySingle<StockLocationBatch>(connection, @"
SELECT b.id AS BatchId,b.product_id AS ProductId,b.batch_no AS BatchNo,b.expiry_date AS ExpiryDate,
       b.qty_base AS TotalQtyBase,
       COALESCE((SELECT SUM(l.assigned_qty_base) FROM physical_audit_locations l
                 WHERE l.batch_id=b.id AND l.active=1),0) AS AssignedQtyBase
FROM batches b JOIN products p ON p.id=b.product_id
WHERE b.id=@batchId AND b.active=1 AND p.active=1;", new { batchId = input.BatchId })
                    ?? throw new ValidationException("That active product batch no longer exists.");
                if (!double.IsFinite(batch.TotalQtyBase) || batch.TotalQtyBase < 0
                    || !double.IsFinite(batch.AssignedQtyBase) || batch.AssignedQtyBase < 0)
                    throw new ValidationException("The batch has an invalid stock or assignment quantity. Review it before transferring.");
                var quantity = input.QuantityBase;
                var target = ReadBin(connection, input.TargetBinId)
                    ?? throw new ValidationException("That Cabinet and Bin is not active. Choose another location.");

                double? sourceQuantity = null;
                var sourceLabel = "Unassigned";
                StockLocationBin? source = null;
                if (input.SourceBinId == 0)
                {
                    var available = batch.TotalQtyBase - batch.AssignedQtyBase;
                    if (available < -QuantityTolerance)
                        throw new ValidationException("The batch's assigned quantity is already above its stock. Review locations before transferring.");
                    if (quantity > available + QuantityTolerance)
                        throw new ValidationException($"Only {available:0.###} is Unassigned in this batch.");
                    if (quantity > available) quantity = available;
                    if (quantity <= QuantityTolerance)
                        throw new ValidationException("Quantity must be greater than zero and available in Unassigned stock.");
                }
                else
                {
                    source = ReadBin(connection, input.SourceBinId)
                        ?? throw new ValidationException("That source Cabinet and Bin is not active.");
                    sourceLabel = source.FullLabel;
                    sourceQuantity = _db.QuerySingle<double?>(connection, @"
SELECT assigned_qty_base FROM physical_audit_locations
WHERE batch_id=@batchId AND bin_id=@binId AND active=1;",
                        new { batchId = input.BatchId, binId = input.SourceBinId });
                    if (sourceQuantity is null)
                        throw new ValidationException("This batch is not assigned to the chosen source location.");
                    if (!double.IsFinite(sourceQuantity.Value) || sourceQuantity.Value < 0)
                        throw new ValidationException("The source location has an invalid quantity. Correct it before transferring.");
                    if (quantity > sourceQuantity.Value + QuantityTolerance)
                        throw new ValidationException($"Only {sourceQuantity.Value:0.###} is available at {source.FullLabel}.");
                    if (quantity > sourceQuantity.Value) quantity = sourceQuantity.Value;
                    if (quantity <= QuantityTolerance)
                        throw new ValidationException("Quantity must be greater than zero and available at the source location.");
                }

                var stamp = Clock.Now();
                if (sourceQuantity.HasValue)
                {
                    var remaining = sourceQuantity.Value - quantity;
                    if (remaining <= 0)
                    {
                        // Keep the old assigned value on this inactive row as evidence. Current
                        // projections exclude it; a later explicit assignment resets the quantity.
                        var sourceChanged = _db.Execute(connection, @"
UPDATE physical_audit_locations SET active=0,updated_at=@at
WHERE batch_id=@batchId AND bin_id=@binId AND active=1;",
                            new { at = stamp, batchId = input.BatchId, binId = input.SourceBinId });
                        if (sourceChanged != 1)
                            throw new ValidationException("The source location changed before it could be transferred; no transfer was committed.");
                    }
                    else
                    {
                        var sourceChanged = _db.Execute(connection, @"
UPDATE physical_audit_locations SET assigned_qty_base=@qty,updated_at=@at
WHERE batch_id=@batchId AND bin_id=@binId AND active=1;",
                            new { qty = remaining, at = stamp, batchId = input.BatchId, binId = input.SourceBinId });
                        if (sourceChanged != 1)
                            throw new ValidationException("The source location changed before it could be transferred; no transfer was committed.");
                    }
                }

                var existing = _db.QuerySingle<LocationRow>(connection, @"
SELECT id AS LocationId,active AS Active,assigned_qty_base AS QtyBase
FROM physical_audit_locations WHERE batch_id=@batchId AND bin_id=@binId;",
                    new { batchId = input.BatchId, binId = input.TargetBinId });
                if (existing is null)
                {
                    var inserted = _db.Execute(connection, @"
INSERT INTO physical_audit_locations
    (bin_id,batch_id,book_qty_base,assigned_qty_base,note,active,created_at,updated_at)
VALUES(@binId,@batchId,@qty,@qty,@note,1,@at,@at);",
                        new { binId = input.TargetBinId, batchId = input.BatchId, qty = quantity,
                            note = CleanNote(input.Note), at = stamp });
                    if (inserted != 1)
                        throw new ValidationException("The destination location could not be written; no transfer was committed.");
                }
                else if (existing.Active)
                {
                    var destinationChanged = _db.Execute(connection, @"
UPDATE physical_audit_locations
SET assigned_qty_base=assigned_qty_base+@qty,note=COALESCE(@note,note),updated_at=@at
WHERE id=@id AND active=1;",
                        new { qty = quantity, note = CleanNote(input.Note), at = stamp, id = existing.LocationId });
                    if (destinationChanged != 1)
                        throw new ValidationException("The destination location changed before it could be transferred; no transfer was committed.");
                }
                else
                {
                    // Returning to an old pair is a new current assignment, not restoration of the
                    // old quantity or its old count. The run snapshot keeps that old evidence.
                    var destinationChanged = _db.Execute(connection, @"
UPDATE physical_audit_locations
SET active=1,assigned_qty_base=@qty,note=@note,counted_qty_base=NULL,counted_at=NULL,counted_by=NULL,updated_at=@at
WHERE id=@id AND active=0;",
                        new { qty = quantity, note = CleanNote(input.Note), at = stamp, id = existing.LocationId });
                    if (destinationChanged != 1)
                        throw new ValidationException("The destination location changed before it could be transferred; no transfer was committed.");
                }

                var totalAfter = _db.QuerySingle<double>(connection,
                    "SELECT qty_base FROM batches WHERE id=@batchId;", new { batchId = input.BatchId });
                var assignedAfter = _db.QuerySingle<double>(connection,
                    "SELECT COALESCE(SUM(assigned_qty_base),0) FROM physical_audit_locations WHERE batch_id=@batchId AND active=1;",
                    new { batchId = input.BatchId });
                if (!double.IsFinite(totalAfter) || Math.Abs(totalAfter - batch.TotalQtyBase) > QuantityTolerance)
                    throw new ValidationException("The batch total changed during a location transfer. The transaction was refused.");
                if (!double.IsFinite(assignedAfter) || assignedAfter < -QuantityTolerance
                    || assignedAfter > totalAfter + QuantityTolerance)
                    throw new ValidationException("Assigned locations cannot exceed the batch total or contain a negative quantity. The transaction was refused.");

                // Keep a live open audit run consistent with this relocation. The synchronization
                // is in the same transaction; completed audit runs are never rewritten.
                var auditLocations = new PhysicalAuditService(_db, _audit, _settings, _permissions, _log);
                if (input.SourceBinId > 0)
                    auditLocations.SynchronizeOpenRunForBatchBin(connection, input.BatchId, input.SourceBinId);
                auditLocations.SynchronizeOpenRunForBatchBin(connection, input.BatchId, input.TargetBinId);

                RecordTransferHistory(connection, actor, batch, source, target, input, quantity, stamp);
                _audit.Record(connection, actor, "Inventory", "stock_location_transfer", "batches",
                    input.BatchId.ToString(CultureInfo.InvariantCulture),
                    oldValue: sourceLabel,
                    newValue: target.FullLabel,
                    details: $"Batch {batch.BatchNo}; quantity {quantity:0.###}; total stock {totalAfter:0.###} unchanged. This is relocation, not opening stock.");
                return ServiceResult.Success();
            });
        }
        catch (ValidationException exception)
        {
            return ServiceResult.Fail(exception.Message);
        }
        catch (Exception exception)
        {
            _log.Error("The product location transfer could not be saved.", exception);
            return ServiceResult.Fail("The location transfer could not be saved. No stock quantity was changed.");
        }
    }

    private List<StockLocationBin> ReadBins(SqliteConnection connection)
    {
        var bins = _db.Query<StockLocationBin>(connection, @"
SELECT COALESCE(bin.id,0) AS BinId,c.id AS CabinetId,c.name AS CabinetName,
       r.row_number AS RowNumber,col.column_number AS ColumnNumber,
       r.custom_name AS RowName,col.custom_name AS ColumnName,bin.custom_name AS BinCustomName
FROM physical_audit_cabinets c
JOIN physical_audit_rows r ON r.cabinet_id=c.id AND r.active=1
JOIN physical_audit_columns col ON col.cabinet_id=c.id AND col.active=1
LEFT JOIN physical_audit_bins bin ON bin.cabinet_id=c.id
  AND bin.row_id=r.id AND bin.column_id=col.id
WHERE c.active=1
ORDER BY c.sort_order,c.name,r.row_number,col.column_number;");
        foreach (var bin in bins) bin.NameOrder = NameOrder();
        return bins;
    }

    private StockLocationBin? ReadBin(SqliteConnection connection, int binId)
    {
        var bin = _db.QuerySingle<StockLocationBin>(connection, @"
SELECT bin.id AS BinId,c.id AS CabinetId,c.name AS CabinetName,
       r.row_number AS RowNumber,col.column_number AS ColumnNumber,
       r.custom_name AS RowName,col.custom_name AS ColumnName,bin.custom_name AS BinCustomName
FROM physical_audit_bins bin
JOIN physical_audit_cabinets c ON c.id=bin.cabinet_id AND c.active=1
JOIN physical_audit_rows r ON r.id=bin.row_id AND r.active=1
JOIN physical_audit_columns col ON col.id=bin.column_id AND col.active=1
WHERE bin.id=@binId;", new { binId });
        if (bin is not null) bin.NameOrder = NameOrder();
        return bin;
    }

    private string NameOrder() => PhysicalAuditLocationLabels.NormalizeOrder(
        _settings.GetString(PhysicalAuditLocationLabels.SettingKey));

    private void RecordTransferHistory(SqliteConnection connection, User actor, StockLocationBatch batch,
        StockLocationBin? source, StockLocationBin target, StockLocationTransferInput input, double quantity, string stamp)
    {
        _db.Execute(connection, @"
INSERT INTO physical_audit_location_history(
    bin_id,cabinet_id,operation,entity_type,entity_id,row_number,column_number,
    old_row_number,old_column_number,old_custom_name,new_custom_name,
    old_label,new_label,old_full_label,new_full_label,product_id,batch_id,quantity_base,
    source_bin_id,destination_bin_id,source_label,destination_label,
    actor_id,actor_name,reason,document_reference,changed_at)
VALUES(@binId,@cabinetId,'transfer','product_location',@batchId,@row,@column,@row,@column,
       NULL,NULL,@sourceLabel,@targetLabel,@sourceFull,@targetFull,@productId,@batchId,@qty,
       @sourceBin,@targetBin,@sourceLabel,@targetLabel,@actorId,@actorName,'Product Edit → Locations','',@at);",
            new
            {
                binId = target.BinId, cabinetId = target.CabinetId, batchId = batch.BatchId,
                row = target.RowNumber, column = target.ColumnNumber,
                sourceLabel = source?.BinLabel ?? "Unassigned", targetLabel = target.BinLabel,
                sourceFull = source?.FullLabel ?? "Unassigned", targetFull = target.FullLabel,
                productId = batch.ProductId, qty = quantity,
                sourceBin = input.SourceBinId == 0 ? (int?)null : input.SourceBinId,
                targetBin = target.BinId, actorId = actor.Id, actorName = actor.Name ?? string.Empty, at = stamp
            });
    }

    private static string? CleanNote(string? note)
    {
        var clean = (note ?? string.Empty).Trim();
        return clean.Length == 0 ? null : clean.Length <= 500 ? clean : clean[..500];
    }
}
