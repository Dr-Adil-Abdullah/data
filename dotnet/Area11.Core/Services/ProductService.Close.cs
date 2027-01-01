using Area11.Core.Models;
using Area11.Core.Utils;
using Microsoft.Data.Sqlite;

namespace Area11.Core.Services;

public sealed partial class ProductService
{
    private sealed class CloseProductRow
    {
        public bool Active { get; set; }
    }

    private string LocationNameOrder() => PhysicalAuditLocationLabels.NormalizeOrder(
        (_settings ?? new SettingsService(_db, _audit, _log, _permissions))
        .GetString(PhysicalAuditLocationLabels.SettingKey));

    private sealed class CloseLocationRow
    {
        public int LocationId { get; set; }
        public int BinId { get; set; }
        public int BatchId { get; set; }
        public int ProductId { get; set; }
        public double QuantityBase { get; set; }
        public int CabinetId { get; set; }
        public string CabinetName { get; set; } = string.Empty;
        public int RowNumber { get; set; }
        public int ColumnNumber { get; set; }
        public string? RowName { get; set; }
        public string? ColumnName { get; set; }
        public string? BinCustomName { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string BatchNo { get; set; } = string.Empty;
        public string BaseUnit { get; set; } = "unit";
    }

    /// <summary>
    /// The owner-only Close Product / Open Product route. Closing never deletes a batch, bill or
    /// movement, and reopening restores the same product row without recreating its identity.
    /// </summary>
    public ServiceResult SetProductClosed(User? actor, int id, bool closed)
    {
        if (closed)
        {
            return actor is null
                ? ServiceResult.Fail("Only the owner can close a product.")
                : Deactivate(actor, id);
        }

        try
        {
            return _db.Tx<ServiceResult>(connection =>
            {
                _db.RequireWriteTransaction(connection);
                var current = RequireProductWriter(connection, actor);
                if (!current.IsOwner) throw new ValidationException("Only the owner can reopen a product.");
                if (id <= 0) throw new ValidationException("Choose an existing product.");
                var row = _db.QuerySingle<CloseProductRow>(connection,
                    "SELECT active AS Active FROM products WHERE id=@id;", new { id })
                    ?? throw new ValidationException("That product no longer exists.");
                if (row.Active) return ServiceResult.Success();

                var changed = _db.Execute(connection,
                    "UPDATE products SET active=1,updated_at=@at WHERE id=@id AND active=0;",
                    new { at = Clock.Now(), id });
                if (changed != 1)
                    throw new ValidationException("The product changed before it could be reopened; no reopen was committed.");
                _audit.Record(connection, current, "Inventory", "product_reactivate", "products", id.ToString(),
                    oldValue: "active: 0", newValue: "active: 1",
                    details: "Reopened by the owner; the same product, batches and history are restored. Old location and batch states are not changed.");
                return ServiceResult.Success();
            });
        }
        catch (ValidationException exception)
        {
            return ServiceResult.Fail(exception.Message);
        }
        catch (Exception exception)
        {
            _log.Error($"Product {id} could not be reopened.", exception);
            return ServiceResult.Fail("The product could not be reopened; no product or location state was changed.");
        }
    }

    /// <summary>Compatibility name for callers that express the lifecycle as an active flag.</summary>
    public ServiceResult SetProductActive(User? actor, int id, bool active) =>
        SetProductClosed(actor, id, !active);

    /// <summary>Called only inside ProductService.Deactivate's write transaction.</summary>
    private void CloseProductInTransaction(SqliteConnection connection, User actor, int id)
    {
        if (!actor.IsOwner) throw new ValidationException("Only the owner can close a product.");
        if (id <= 0) throw new ValidationException("Choose an existing product.");
        var row = _db.QuerySingle<CloseProductRow>(connection,
            "SELECT active AS Active FROM products WHERE id=@id;", new { id })
            ?? throw new ValidationException("That product no longer exists.");
        if (!row.Active) return;

        // The previous lifecycle rule is about CURRENT BIN ASSIGNMENTS, not about moving or
        // deleting Unassigned stock. A product may be closed with Unassigned stock; its batch total
        // stays exactly as it was. Every active assigned quantity, including a legacy negative or
        // invalid value, must instead be explicitly corrected before closing.
        var locations = _db.Query<CloseLocationRow>(connection, @"
SELECT l.id AS LocationId,l.bin_id AS BinId,l.batch_id AS BatchId,b.product_id AS ProductId,
       l.assigned_qty_base AS QuantityBase,bin.cabinet_id AS CabinetId,c.name AS CabinetName,
       br.row_number AS RowNumber,bc.column_number AS ColumnNumber,
       br.custom_name AS RowName,bc.custom_name AS ColumnName,bin.custom_name AS BinCustomName,
       p.name AS ProductName,b.batch_no AS BatchNo,p.base_unit AS BaseUnit
FROM physical_audit_locations l
JOIN batches b ON b.id=l.batch_id
JOIN products p ON p.id=b.product_id
JOIN physical_audit_bins bin ON bin.id=l.bin_id
JOIN physical_audit_cabinets c ON c.id=bin.cabinet_id
JOIN physical_audit_rows br ON br.id=bin.row_id
JOIN physical_audit_columns bc ON bc.id=bin.column_id
WHERE l.active=1 AND b.product_id=@productId
ORDER BY l.id;", new { productId = id });

        var remaining = locations.Where(location =>
            !double.IsFinite(location.QuantityBase) || location.QuantityBase != 0d).ToList();
        if (remaining.Count > 0)
        {
            var order = LocationNameOrder();
            var details = remaining.Select(location =>
                PhysicalAuditLocationLabels.FullLabel(location.CabinetName,
                    PhysicalAuditLocationLabels.Build(location.RowNumber, location.ColumnNumber,
                        location.RowName, location.ColumnName, location.BinCustomName, order))
                + ": " + location.ProductName + " / " + location.BatchNo + " = "
                + (double.IsFinite(location.QuantityBase)
                    ? Qty.Format(location.QuantityBase) + " " + location.BaseUnit
                    : "invalid quantity " + location.BaseUnit));
            throw new ValidationException("Cannot close product " + id
                + ". Every active assigned bin quantity must be zero; Unassigned stock is not moved automatically. "
                + "Remaining assigned quantities: " + string.Join("; ", details)
                + ". Correct or explicitly unassign them first; nothing was deleted, moved, or automatically unassigned.");
        }

        DeactivateZeroLocations(connection, locations, actor);

        var changed = _db.Execute(connection,
            "UPDATE products SET active=0,updated_at=@at WHERE id=@id AND active=1;",
            new { at = Clock.Now(), id });
        if (changed != 1)
            throw new ValidationException("The product changed before it could be closed; no close was committed.");
        _audit.Record(connection, actor, "Inventory", "product_deactivate", "products", id.ToString(),
            oldValue: "active: 1", newValue: "active: 0",
            details: "Closed by the owner; history, batches, Unassigned stock and bills are kept. Old location and batch states are not reopened automatically.");
    }

    private void DeactivateZeroLocations(SqliteConnection connection, IReadOnlyList<CloseLocationRow> locations,
        User actor)
    {
        var stamp = Clock.Now();
        var order = LocationNameOrder();
        foreach (var row in locations)
        {
            var changed = _db.Execute(connection, @"
UPDATE physical_audit_locations SET active=0,updated_at=@at
WHERE id=@id AND active=1 AND assigned_qty_base=0;",
                new { at = stamp, id = row.LocationId });
            if (changed != 1)
                throw new ValidationException("A zero-quantity location changed before it could be closed; no close was committed.");

            var label = PhysicalAuditLocationLabels.Build(row.RowNumber, row.ColumnNumber,
                row.RowName, row.ColumnName, row.BinCustomName, order);
            var fullLabel = PhysicalAuditLocationLabels.FullLabel(row.CabinetName, label);
            _db.Execute(connection, @"
INSERT INTO physical_audit_location_history(
    bin_id,cabinet_id,operation,entity_type,entity_id,row_number,column_number,
    old_row_number,old_column_number,old_custom_name,new_custom_name,
    old_label,new_label,old_full_label,new_full_label,product_id,batch_id,quantity_base,
    source_bin_id,destination_bin_id,source_label,destination_label,
    actor_id,actor_name,reason,document_reference,changed_at)
VALUES(@binId,@cabinetId,'close_zero_deactivate','location',@locationId,
    @rowNumber,@columnNumber,@rowNumber,@columnNumber,@customName,@customName,
    @label,@label,@fullLabel,@fullLabel,@productId,@batchId,0,
    NULL,NULL,NULL,NULL,@actorId,@actorName,@reason,'',@at);",
                new
                {
                    binId = row.BinId,
                    cabinetId = row.CabinetId,
                    locationId = row.LocationId,
                    rowNumber = row.RowNumber,
                    columnNumber = row.ColumnNumber,
                    customName = row.BinCustomName,
                    label,
                    fullLabel,
                    productId = row.ProductId,
                    batchId = row.BatchId,
                    actorId = actor.Id,
                    actorName = actor.Name ?? string.Empty,
                    reason = "Product closed; zero-quantity assignment retained as inactive evidence.",
                    at = stamp
                });
        }
    }
}
