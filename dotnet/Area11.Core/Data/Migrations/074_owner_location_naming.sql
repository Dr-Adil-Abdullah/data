-- Owner location naming and current batch allocations (Scope A).
-- This is additive. Existing audit runs, counted values, batches, bills and the legacy
-- stock_batch_locations table are retained. The legacy table is backfilled once; after this
-- migration physical_audit_locations is the single current allocation book.

ALTER TABLE physical_audit_rows ADD COLUMN custom_name TEXT;
ALTER TABLE physical_audit_columns ADD COLUMN custom_name TEXT;
ALTER TABLE physical_audit_bins ADD COLUMN custom_name TEXT;

-- Keep the legacy table available to an upgrade even if an older database did not have 073.
-- CREATE IF NOT EXISTS is a no-op for the normal 001–073 upgrade path.
CREATE TABLE IF NOT EXISTS stock_batch_locations (
  id          INTEGER PRIMARY KEY AUTOINCREMENT,
  batch_id    INTEGER NOT NULL REFERENCES batches(id) ON DELETE CASCADE,
  bin_id      INTEGER NOT NULL REFERENCES physical_audit_bins(id) ON DELETE CASCADE,
  qty_base    REAL NOT NULL CHECK(qty_base >= 0),
  note        TEXT,
  created_at  TEXT NOT NULL DEFAULT (datetime('now','localtime')),
  updated_at  TEXT NOT NULL DEFAULT (datetime('now','localtime')),
  UNIQUE(batch_id, bin_id)
);

ALTER TABLE physical_audit_locations ADD COLUMN assigned_qty_base REAL NOT NULL DEFAULT 0
    CHECK (assigned_qty_base >= 0);
ALTER TABLE physical_audit_locations ADD COLUMN active INTEGER NOT NULL DEFAULT 1
    CHECK (active IN (0,1));

-- A legacy live allocation is authoritative when both tables contain the same pair. Otherwise
-- the original audit book quantity is the best available current assignment. No run snapshot is
-- updated by either statement.
UPDATE physical_audit_locations
SET assigned_qty_base = COALESCE(
    (SELECT s.qty_base FROM stock_batch_locations s
     WHERE s.batch_id=physical_audit_locations.batch_id
       AND s.bin_id=physical_audit_locations.bin_id),
    book_qty_base);

INSERT INTO physical_audit_locations
    (bin_id,batch_id,book_qty_base,assigned_qty_base,note,active,created_at,updated_at)
SELECT s.bin_id,s.batch_id,s.qty_base,s.qty_base,s.note,1,s.created_at,s.updated_at
FROM stock_batch_locations s
WHERE NOT EXISTS (
    SELECT 1 FROM physical_audit_locations l
    WHERE l.batch_id=s.batch_id AND l.bin_id=s.bin_id);

CREATE INDEX ix_owner_locations_active_batch
    ON physical_audit_locations(active, batch_id);
CREATE INDEX ix_owner_locations_active_bin
    ON physical_audit_locations(active, bin_id);

-- Names are optional and scoped to one cabinet. Blank names are stored as NULL by the service,
-- so the partial unique indexes do not turn repeated automatic labels into duplicates.
CREATE UNIQUE INDEX ux_owner_row_custom_name
    ON physical_audit_rows(cabinet_id, custom_name COLLATE NOCASE)
    WHERE custom_name IS NOT NULL;
CREATE UNIQUE INDEX ux_owner_column_custom_name
    ON physical_audit_columns(cabinet_id, custom_name COLLATE NOCASE)
    WHERE custom_name IS NOT NULL;
CREATE UNIQUE INDEX ux_owner_bin_custom_name
    ON physical_audit_bins(cabinet_id, custom_name COLLATE NOCASE)
    WHERE custom_name IS NOT NULL;

-- Denormalized labels preserve exactly what an owner saw on a historical run date. Later renames
-- must not rewrite those snapshots.
ALTER TABLE physical_audit_run_bins ADD COLUMN location_label TEXT;
ALTER TABLE physical_audit_run_bins ADD COLUMN full_label TEXT;
ALTER TABLE physical_audit_run_items ADD COLUMN location_label TEXT;
ALTER TABLE physical_audit_run_items ADD COLUMN full_label TEXT;
UPDATE physical_audit_run_bins
SET location_label = 'Column ' || column_number || ', Row ' || row_number,
    full_label = cabinet_name || ' > Column ' || column_number || ', Row ' || row_number;
UPDATE physical_audit_run_items
SET location_label = 'Column ' || column_number || ', Row ' || row_number,
    full_label = cabinet_name || ' > Column ' || column_number || ', Row ' || row_number;

CREATE TABLE physical_audit_location_history (
    id                   INTEGER PRIMARY KEY AUTOINCREMENT,
    bin_id               INTEGER NOT NULL REFERENCES physical_audit_bins(id),
    cabinet_id           INTEGER NOT NULL REFERENCES physical_audit_cabinets(id),
    operation            TEXT NOT NULL,
    entity_type          TEXT NOT NULL DEFAULT 'bin',
    entity_id            INTEGER NOT NULL DEFAULT 0,
    row_number           INTEGER NOT NULL,
    column_number        INTEGER NOT NULL,
    old_row_number       INTEGER NOT NULL,
    old_column_number    INTEGER NOT NULL,
    old_custom_name      TEXT,
    new_custom_name      TEXT,
    old_label            TEXT NOT NULL,
    new_label            TEXT NOT NULL,
    old_full_label       TEXT NOT NULL,
    new_full_label       TEXT NOT NULL,
    product_id           INTEGER,
    batch_id             INTEGER,
    quantity_base        REAL,
    source_bin_id        INTEGER,
    destination_bin_id   INTEGER,
    source_label         TEXT,
    destination_label    TEXT,
    actor_id             INTEGER NOT NULL,
    actor_name           TEXT NOT NULL,
    reason               TEXT NOT NULL DEFAULT '',
    document_reference   TEXT NOT NULL DEFAULT '',
    changed_at           TEXT NOT NULL
);
CREATE INDEX ix_owner_location_history_bin ON physical_audit_location_history(bin_id, id);
CREATE INDEX ix_owner_location_history_cabinet
    ON physical_audit_location_history(cabinet_id, changed_at, id);

CREATE TRIGGER trg_owner_location_history_no_update
BEFORE UPDATE ON physical_audit_location_history
BEGIN
    SELECT RAISE(ABORT, 'Location history is immutable.');
END;
CREATE TRIGGER trg_owner_location_history_no_delete
BEFORE DELETE ON physical_audit_location_history
BEGIN
    SELECT RAISE(ABORT, 'Location history is immutable.');
END;

-- Service transactions validate the same rule. These triggers are a final database backstop for
-- direct writes; inactive evidence rows do not count as current assignments.
CREATE TRIGGER trg_owner_assignment_before_insert
BEFORE INSERT ON physical_audit_locations
WHEN NEW.active=1 AND (
    NEW.assigned_qty_base < 0
    OR (NEW.assigned_qty_base > 0
        AND NEW.assigned_qty_base > COALESCE((SELECT qty_base FROM batches WHERE id=NEW.batch_id AND active=1), 0))
    OR (NEW.assigned_qty_base > 0
        AND (SELECT COALESCE(SUM(assigned_qty_base), 0) FROM physical_audit_locations
             WHERE batch_id=NEW.batch_id AND active=1) + NEW.assigned_qty_base
            > COALESCE((SELECT qty_base FROM batches WHERE id=NEW.batch_id AND active=1), 0)))
BEGIN
    SELECT RAISE(ABORT, 'Assigned quantity cannot exceed active batch Total Stock.');
END;

CREATE TRIGGER trg_owner_assignment_before_update
BEFORE UPDATE OF assigned_qty_base, batch_id, bin_id, active ON physical_audit_locations
WHEN NEW.active=1 AND (
    NEW.assigned_qty_base < 0
    OR (NEW.assigned_qty_base > 0
        AND NEW.assigned_qty_base > COALESCE((SELECT qty_base FROM batches WHERE id=NEW.batch_id AND active=1), 0))
    OR (NEW.assigned_qty_base > 0
        AND (SELECT COALESCE(SUM(assigned_qty_base), 0) FROM physical_audit_locations
             WHERE batch_id=NEW.batch_id AND active=1 AND id<>OLD.id) + NEW.assigned_qty_base
            > COALESCE((SELECT qty_base FROM batches WHERE id=NEW.batch_id AND active=1), 0)))
BEGIN
    SELECT RAISE(ABORT, 'Assigned quantity cannot exceed active batch Total Stock.');
END;
