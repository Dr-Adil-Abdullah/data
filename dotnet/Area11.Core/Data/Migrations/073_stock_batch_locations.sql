-- Live physical stock allocation, separate from the immutable physical-audit count book.
-- A batch's quantity not present in this table is Unassigned. Moving quantity between bins
-- changes only these rows; batches.qty_base and the stock ledger are never changed.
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
CREATE INDEX IF NOT EXISTS idx_stock_batch_locations_batch ON stock_batch_locations(batch_id);
CREATE INDEX IF NOT EXISTS idx_stock_batch_locations_bin ON stock_batch_locations(bin_id);
