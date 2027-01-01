using Area11.Core.Models;
using Area11.Core.Utils;
using Microsoft.Data.Sqlite;
using System.Globalization;

namespace Area11.Core.Services;

public sealed partial class PhysicalAuditService
{
    private sealed class PendingNameChange
    {
        public string Kind { get; init; } = string.Empty;
        public int Id { get; init; }
        public string? OldCustomName { get; init; }
        public string? NewCustomName { get; init; }
    }

    /// <summary>Save owner display names without changing stable coordinates or historical runs.</summary>
    public ServiceResult SaveLocationNames(User? user, PhysicalAuditLocationNameInput input)
    {
        try
        {
            return _db.Tx<ServiceResult>(connection =>
            {
                var actor = OwnerOnly(WriteUser(connection, user));
                if (input is null || input.CabinetId <= 0)
                    throw new ValidationException("Open a cabinet first.");
                if (_db.QuerySingle<int?>(connection,
                        "SELECT id FROM physical_audit_cabinets WHERE id=@id AND active=1;",
                        new { id = input.CabinetId }) is null)
                    throw new ValidationException("That cabinet is not active or no longer exists.");

                var rows = input.Rows ?? new List<PhysicalAuditDimension>();
                var columns = input.Columns ?? new List<PhysicalAuditDimension>();
                var bins = input.Bins ?? new List<PhysicalAuditBin>();
                ValidateNameDraft(connection, input.CabinetId, rows, columns, bins);
                var oldBins = ReadNameBins(connection, input.CabinetId)
                    .ToDictionary(bin => bin.Id, bin => bin);
                var changes = new List<PendingNameChange>();
                var reason = CleanText(input.Reason, 500);
                var document = CleanText(input.DocumentReference, 200);
                var stamp = Clock.Now();

                foreach (var row in rows)
                {
                    var before = NameDimension(connection, input.CabinetId, "row", row.Id)!;
                    var afterName = CleanLocationName(row.CustomName);
                    EnsureNameAvailable(connection, input.CabinetId, "row", row.Id, afterName);
                    if (string.Equals(before.CustomName, afterName, StringComparison.Ordinal)) continue;
                    _db.Execute(connection,
                        "UPDATE physical_audit_rows SET custom_name=@name WHERE id=@id;",
                        new { name = afterName, id = row.Id });
                    changes.Add(new PendingNameChange
                    {
                        Kind = "row", Id = row.Id, OldCustomName = before.CustomName, NewCustomName = afterName
                    });
                }
                foreach (var column in columns)
                {
                    var before = NameDimension(connection, input.CabinetId, "column", column.Id)!;
                    var afterName = CleanLocationName(column.CustomName);
                    EnsureNameAvailable(connection, input.CabinetId, "column", column.Id, afterName);
                    if (string.Equals(before.CustomName, afterName, StringComparison.Ordinal)) continue;
                    _db.Execute(connection,
                        "UPDATE physical_audit_columns SET custom_name=@name WHERE id=@id;",
                        new { name = afterName, id = column.Id });
                    changes.Add(new PendingNameChange
                    {
                        Kind = "column", Id = column.Id, OldCustomName = before.CustomName, NewCustomName = afterName
                    });
                }
                foreach (var bin in bins)
                {
                    var before = oldBins[bin.Id];
                    var afterName = CleanLocationName(bin.CustomName);
                    EnsureBinNameAvailable(connection, input.CabinetId, bin.Id, afterName);
                    if (string.Equals(before.CustomName, afterName, StringComparison.Ordinal)) continue;
                    _db.Execute(connection,
                        "UPDATE physical_audit_bins SET custom_name=@name,updated_at=@at WHERE id=@id;",
                        new { name = afterName, at = stamp, id = bin.Id });
                    changes.Add(new PendingNameChange
                    {
                        Kind = "bin", Id = bin.Id, OldCustomName = before.CustomName, NewCustomName = afterName
                    });
                }

                // All writes are complete before history is captured. Thus a row and column renamed
                // together produce original-versus-final labels, not a misleading intermediate label.
                foreach (var change in changes)
                {
                    var affected = change.Kind == "bin"
                        ? oldBins.Values.Where(bin => bin.Id == change.Id)
                        : oldBins.Values.Where(bin => change.Kind == "row"
                            ? bin.RowId == change.Id : bin.ColumnId == change.Id);
                    foreach (var oldBin in affected)
                    {
                        var newBin = NameBinById(connection, oldBin.Id)
                            ?? throw new ValidationException("A renamed location could not be verified.");
                        RecordBinNameHistory(connection, actor, oldBin, newBin, change,
                            reason, document, stamp);
                    }
                }

                _audit.Record(connection, actor, "PhysicalAudit", "location_names_saved",
                    "physical_audit_cabinets", input.CabinetId.ToString(CultureInfo.InvariantCulture),
                    newValue: "Owner row, column and bin names saved; stable IDs and historical labels retained.",
                    details: string.IsNullOrWhiteSpace(reason) ? document : reason + (document.Length == 0 ? string.Empty : " · " + document));
                return ServiceResult.Success();
            });
        }
        catch (Exception exception)
        {
            return WriteFailure(_log, "The location names could not be saved.", exception);
        }
    }

    public ServiceResult RenameBin(User? user, int binId, string? customName,
        string? reason = null, string? documentReference = null)
    {
        try
        {
            var cabinetId = _db.Read(connection => _db.QuerySingle<int?>(connection,
                "SELECT cabinet_id FROM physical_audit_bins WHERE id=@id;", new { id = binId }))
                ?? throw new ValidationException("That bin no longer exists.");
            return SaveLocationNames(user, new PhysicalAuditLocationNameInput
            {
                CabinetId = cabinetId,
                Bins = new List<PhysicalAuditBin> { new() { Id = binId, CustomName = customName } },
                Reason = reason,
                DocumentReference = documentReference
            });
        }
        catch (Exception exception)
        {
            return WriteFailure(_log, "The bin name could not be saved.", exception);
        }
    }

    public ServiceResult ClearBinName(User? user, int binId, string? reason = null,
        string? documentReference = null) => RenameBin(user, binId, null, reason, documentReference);

    public ServiceResult<List<PhysicalAuditLocationHistory>> LocationHistory(
        User? user, int? binId = null, int? cabinetId = null)
    {
        try
        {
            return _db.Snapshot(connection =>
            {
                ReadUser(connection, user);
                var clauses = new List<string>();
                if (binId.HasValue) clauses.Add("h.bin_id=@binId");
                if (cabinetId.HasValue) clauses.Add("h.cabinet_id=@cabinetId");
                var where = clauses.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", clauses);
                var rows = _db.Query<PhysicalAuditLocationHistory>(connection, @"
SELECT h.id AS Id,h.bin_id AS BinId,h.cabinet_id AS CabinetId,h.operation AS Operation,
       h.entity_type AS EntityType,h.entity_id AS EntityId,h.row_number AS RowNumber,
       h.column_number AS ColumnNumber,h.old_custom_name AS OldCustomName,h.new_custom_name AS NewCustomName,
       h.old_label AS OldLabel,h.new_label AS NewLabel,h.old_full_label AS OldFullLabel,
       h.new_full_label AS NewFullLabel,h.product_id AS ProductId,h.batch_id AS BatchId,
       h.quantity_base AS QuantityBase,h.source_bin_id AS SourceBinId,h.destination_bin_id AS DestinationBinId,
       h.source_label AS SourceLabel,h.destination_label AS DestinationLabel,h.actor_id AS ActorId,
       h.actor_name AS ActorName,h.reason AS Reason,h.document_reference AS DocumentReference,
       h.changed_at AS ChangedAt
FROM physical_audit_location_history h" + where + " ORDER BY h.changed_at DESC,h.id DESC LIMIT 500;",
                    new { binId, cabinetId });
                return ServiceResult<List<PhysicalAuditLocationHistory>>.Success(rows);
            });
        }
        catch (Exception exception)
        {
            return ReadFailure<List<PhysicalAuditLocationHistory>>(_log, "Location history could not be read.", exception);
        }
    }

    private string NameOrder() => PhysicalAuditLocationLabels.NormalizeOrder(
        _settings.GetString(PhysicalAuditLocationLabels.SettingKey));

    private static string? CleanLocationName(string? value)
    {
        var error = PhysicalAuditLayoutRules.CustomNameError(value);
        if (error is not null) throw new ValidationException(error);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private void ValidateNameDraft(SqliteConnection connection, int cabinetId,
        IReadOnlyList<PhysicalAuditDimension> rows, IReadOnlyList<PhysicalAuditDimension> columns,
        IReadOnlyList<PhysicalAuditBin> bins)
    {
        var rowIds = new HashSet<int>();
        var columnIds = new HashSet<int>();
        var binIds = new HashSet<int>();
        foreach (var row in rows)
        {
            if (row is null || row.Id <= 0 || !rowIds.Add(row.Id))
                throw new ValidationException("A row was selected twice or has no stable identity.");
            CleanLocationName(row.CustomName);
            if (NameDimension(connection, cabinetId, "row", row.Id) is null)
                throw new ValidationException("A selected row no longer belongs to this cabinet.");
        }
        foreach (var column in columns)
        {
            if (column is null || column.Id <= 0 || !columnIds.Add(column.Id))
                throw new ValidationException("A column was selected twice or has no stable identity.");
            CleanLocationName(column.CustomName);
            if (NameDimension(connection, cabinetId, "column", column.Id) is null)
                throw new ValidationException("A selected column no longer belongs to this cabinet.");
        }
        foreach (var bin in bins)
        {
            if (bin is null || bin.Id <= 0 || !binIds.Add(bin.Id))
                throw new ValidationException("A bin was selected twice or has no stable identity.");
            CleanLocationName(bin.CustomName);
            var stored = NameBinById(connection, bin.Id)
                ?? throw new ValidationException("A selected bin no longer exists.");
            if (stored.CabinetId != cabinetId)
                throw new ValidationException("A selected bin belongs to another cabinet.");
        }
    }

    private PhysicalAuditDimension? NameDimension(SqliteConnection connection, int cabinetId, string kind, int id)
    {
        var table = kind == "row" ? "physical_audit_rows" : "physical_audit_columns";
        var number = kind == "row" ? "row_number" : "column_number";
        return _db.QuerySingle<PhysicalAuditDimension>(connection, $@"
SELECT id AS Id,{number} AS Number,custom_name AS CustomName,active AS Active
FROM {table} WHERE cabinet_id=@cabinetId AND id=@id;", new { cabinetId, id });
    }

    private void EnsureNameAvailable(SqliteConnection connection, int cabinetId, string kind, int id, string? name)
    {
        if (name is null) return;
        var table = kind == "row" ? "physical_audit_rows" : "physical_audit_columns";
        var duplicate = _db.QuerySingle<int?>(connection, $@"
SELECT id FROM {table}
WHERE cabinet_id=@cabinetId AND id<>@id AND custom_name=@name COLLATE NOCASE;",
            new { cabinetId, id, name });
        if (duplicate is not null)
            throw new ValidationException($"Another {kind} in this cabinet already uses that name (names are case-insensitive).");
    }

    private void EnsureBinNameAvailable(SqliteConnection connection, int cabinetId, int id, string? name)
    {
        if (name is null) return;
        var duplicate = _db.QuerySingle<int?>(connection, @"
SELECT id FROM physical_audit_bins
WHERE cabinet_id=@cabinetId AND id<>@id AND custom_name=@name COLLATE NOCASE;",
            new { cabinetId, id, name });
        if (duplicate is not null)
            throw new ValidationException("Another bin in this cabinet already uses that name (names are case-insensitive).");
    }

    private List<PhysicalAuditBin> ReadNameBins(SqliteConnection connection, int cabinetId)
    {
        var ids = _db.Query<int>(connection,
            "SELECT id FROM physical_audit_bins WHERE cabinet_id=@cabinetId ORDER BY id;", new { cabinetId });
        return ids.Select(id => NameBinById(connection, id)!).ToList();
    }

    private PhysicalAuditBin? NameBinById(SqliteConnection connection, int binId)
    {
        var bin = _db.QuerySingle<PhysicalAuditBin>(connection, @"
SELECT b.id,b.cabinet_id AS CabinetId,c.name AS CabinetName,b.row_id AS RowId,b.column_id AS ColumnId,
       br.row_number AS RowNumber,bc.column_number AS ColumnNumber,
       br.custom_name AS RowName,bc.custom_name AS ColumnName,b.custom_name AS CustomName,
       b.checked,b.checked_at AS CheckedAt,b.checked_by AS CheckedById,b.note
FROM physical_audit_bins b
JOIN physical_audit_cabinets c ON c.id=b.cabinet_id
JOIN physical_audit_rows br ON br.id=b.row_id
JOIN physical_audit_columns bc ON bc.id=b.column_id
WHERE b.id=@id;", new { id = binId });
        if (bin is not null) bin.NameOrder = NameOrder();
        return bin;
    }

    private void RecordBinNameHistory(SqliteConnection connection, User actor, PhysicalAuditBin before,
        PhysicalAuditBin after, PendingNameChange change, string reason, string document, string stamp)
    {
        _db.Execute(connection, @"
INSERT INTO physical_audit_location_history(
    bin_id,cabinet_id,operation,entity_type,entity_id,row_number,column_number,
    old_row_number,old_column_number,old_custom_name,new_custom_name,
    old_label,new_label,old_full_label,new_full_label,actor_id,actor_name,
    reason,document_reference,changed_at)
VALUES(@binId,@cabinetId,'rename',@entityType,@entityId,@row,@column,@row,@column,
       @oldCustom,@newCustom,@oldLabel,@newLabel,@oldFull,@newFull,@actorId,@actorName,@reason,@document,@at);",
            new
            {
                binId = after.Id, cabinetId = after.CabinetId, entityType = change.Kind,
                entityId = change.Id, row = after.RowNumber, column = after.ColumnNumber,
                oldCustom = change.OldCustomName, newCustom = change.NewCustomName,
                oldLabel = before.LocationLabel, newLabel = after.LocationLabel,
                oldFull = before.FullLabel, newFull = after.FullLabel,
                actorId = actor.Id, actorName = actor.Name, reason, document, at = stamp
            });
    }
}
