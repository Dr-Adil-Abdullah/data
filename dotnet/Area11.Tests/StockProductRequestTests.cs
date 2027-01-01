using Area11.Core.Models;
using Area11.Core.Services;
using Xunit;

namespace Area11.Tests;

/// <summary>
/// Synthetic, real-schema regressions for the owner's Stock/product request. Every database is a
/// throw-away TestDatabase copy; no shop file, ProgramData directory or real bill is touched.
/// </summary>
public sealed class StockProductRequestTests
{
    private static ProductService Products(TestDatabase test) =>
        new(test.Database, test.Audit, test.Log,
            permissions: TestData.Permissions(test), settings: test.Settings);

    private static StockLocationService Locations(TestDatabase test) =>
        new(test.Database, test.Audit, TestData.Permissions(test), test.Log);

    private static void Execute(TestDatabase test, string sql, object? parameters = null) =>
        test.Database.Tx(connection => { test.Database.Execute(connection, sql, parameters); });

    private static double BatchQuantity(TestDatabase test, int productId) =>
        test.Database.Read(connection => test.Database.QuerySingle<double>(connection,
            "SELECT COALESCE(SUM(qty_base),0) FROM batches WHERE product_id=@productId AND active=1;",
            new { productId }));

    [Fact]
    public void CloseProduct_IsOwnerOnly_KeepsTheStockRule_AndReopensTheSameRow()
    {
        using var test = new TestDatabase();
        var products = Products(test);
        var productId = TestData.AddProduct(test, batchQty: 100, name: "Synthetic close product");

        // The previous lifecycle rule leaves Unassigned stock and its batch total untouched.
        var unassigned = products.SetProductClosed(TestData.Owner, productId, closed: true);
        Assert.True(unassigned.Ok, unassigned.Error);
        Assert.Equal(100d, BatchQuantity(test, productId));
        Assert.Equal(0L, test.Database.Read(connection => test.Database.QuerySingle<long>(connection,
            "SELECT active FROM products WHERE id=@id;", new { id = productId })));
        Assert.True(products.SetProductClosed(TestData.Owner, productId, closed: false).Ok);

        // A manager with the ordinary product read grant still cannot use the owner-only route.
        var manager = TestData.AddUser(test, "manager");
        Assert.True(TestData.Permissions(test).Set(TestData.Owner, manager.Id, Modules.Products, true).Ok);
        Assert.False(products.SetProductClosed(manager, productId, closed: true).Ok);

        // Correct the synthetic batch to zero, close, then use the very same route to reopen.
        Execute(test, "UPDATE batches SET qty_base=0 WHERE product_id=@productId;", new { productId });
        Assert.True(products.SetProductClosed(TestData.Owner, productId, closed: true).Ok);
        Assert.Equal(0L, test.Database.Read(connection => test.Database.QuerySingle<long>(connection,
            "SELECT active FROM products WHERE id=@id;", new { id = productId })));
        Assert.True(products.SetProductClosed(TestData.Owner, productId, closed: false).Ok);
        Assert.Equal(1L, test.Database.Read(connection => test.Database.QuerySingle<long>(connection,
            "SELECT active FROM products WHERE id=@id;", new { id = productId })));

        // Reopening does not require deleting or recreating the product/batch identity.
        Assert.Equal(0d, BatchQuantity(test, productId));
        Assert.Equal(1, test.Database.Read(connection => test.Database.QuerySingle<int>(connection,
            "SELECT COUNT(*) FROM products WHERE id=@id;", new { id = productId })));
    }

    [Fact]
    public void CloseProduct_RefusesNonzeroAssignment_AndRetainsZeroAssignmentEvidence()
    {
        using var test = new TestDatabase();
        var products = Products(test);
        var productId = TestData.AddProduct(test, batchQty: 5, name: "Synthetic lifecycle location");
        var audit = new PhysicalAuditService(test.Database, test.Audit, test.Settings,
            TestData.Permissions(test), test.Log);
        Assert.True(audit.CreateCabinet(TestData.Owner, "Synthetic lifecycle cabinet", 1, 1).Ok);
        var cabinetId = test.Database.Read(connection => test.Database.QuerySingle<int>(connection,
            "SELECT id FROM physical_audit_cabinets WHERE name='Synthetic lifecycle cabinet';"));
        Assert.True(audit.EnsureBin(TestData.Owner, cabinetId, 1, 1).Ok);
        var binId = test.Database.Read(connection => test.Database.QuerySingle<int>(connection,
            "SELECT id FROM physical_audit_bins WHERE cabinet_id=@cabinetId;", new { cabinetId }));
        var batchId = test.Database.Read(connection => test.Database.QuerySingle<int>(connection,
            "SELECT id FROM batches WHERE product_id=@productId;", new { productId }));
        Execute(test, @"
INSERT INTO physical_audit_locations(bin_id,batch_id,book_qty_base,assigned_qty_base,active)
VALUES(@binId,@batchId,2,2,1);", new { binId, batchId });
        var locationId = test.Database.Read(connection => test.Database.QuerySingle<int>(connection,
            "SELECT id FROM physical_audit_locations WHERE batch_id=@batchId;", new { batchId }));

        var refused = products.SetProductClosed(TestData.Owner, productId, closed: true);
        Assert.False(refused.Ok);
        Assert.Equal(1L, test.Database.Read(connection => test.Database.QuerySingle<long>(connection,
            "SELECT active FROM products WHERE id=@id;", new { id = productId })));
        Assert.Equal(1L, test.Database.Read(connection => test.Database.QuerySingle<long>(connection,
            "SELECT active FROM physical_audit_locations WHERE id=@id;", new { id = locationId })));
        Assert.Equal(5d, BatchQuantity(test, productId));

        // Once the synthetic assignment is explicitly corrected to zero, close retains that row as
        // inactive evidence and writes the actor/timestamp history instead of deleting it.
        Execute(test, "UPDATE physical_audit_locations SET assigned_qty_base=0 WHERE id=@id;", new { id = locationId });
        Assert.True(products.SetProductClosed(TestData.Owner, productId, closed: true).Ok);
        Assert.Equal(0L, test.Database.Read(connection => test.Database.QuerySingle<long>(connection,
            "SELECT active FROM physical_audit_locations WHERE id=@id;", new { id = locationId })));
        var evidence = test.Database.Read(connection => test.Database.QuerySingle<PhysicalAuditLocationHistory>(connection, @"
SELECT id,actor_id AS ActorId,operation,changed_at AS ChangedAt
FROM physical_audit_location_history WHERE operation='close_zero_deactivate' AND entity_id=@locationId;",
            new { locationId }));
        Assert.NotNull(evidence);
        Assert.Equal(TestData.Owner.Id, evidence.ActorId);
        Assert.False(string.IsNullOrWhiteSpace(evidence.ChangedAt));

        Assert.True(products.SetProductClosed(TestData.Owner, productId, closed: false).Ok);
        Assert.Equal(0L, test.Database.Read(connection => test.Database.QuerySingle<long>(connection,
            "SELECT active FROM physical_audit_locations WHERE id=@id;", new { id = locationId })));
    }

    [Fact]
    public void LocationTransfer_MovesUnassignedAndBinQuantities_WithoutChangingBatchTotal()
    {
        using var test = new TestDatabase();
        var productId = TestData.AddProduct(test, batchQty: 100, name: "Synthetic location product");
        var audit = new PhysicalAuditService(test.Database, test.Audit, test.Settings,
            TestData.Permissions(test), test.Log);
        Assert.True(audit.CreateCabinet(TestData.Owner, "Synthetic Cabinet", 1, 2).Ok);
        var cabinetId = test.Database.Read(connection => test.Database.QuerySingle<int>(connection,
            "SELECT id FROM physical_audit_cabinets WHERE name='Synthetic Cabinet';"));
        var locations = Locations(test);
        var blank = locations.Get(TestData.Owner, productId);
        Assert.True(blank.Ok, blank.Error);
        var blankBins = blank.Value!.Bins;
        Assert.Equal(2, blankBins.Count);
        Assert.All(blankBins, bin => Assert.Equal(0, bin.BinId));

        Assert.True(audit.EnsureBin(TestData.Owner, cabinetId, 1, 1).Ok);
        Assert.True(audit.EnsureBin(TestData.Owner, cabinetId, 1, 2).Ok);
        var binIds = test.Database.Read(connection => test.Database.Query<int>(connection,
            "SELECT id FROM physical_audit_bins ORDER BY id;"));
        Assert.Equal(2, binIds.Count);
        var batchId = test.Database.Read(connection => test.Database.QuerySingle<int>(connection,
            "SELECT id FROM batches WHERE product_id=@productId;", new { productId }));

        var assigned = locations.Transfer(TestData.Owner, new StockLocationTransferInput
        {
            BatchId = batchId, SourceBinId = 0, TargetBinId = binIds[0], QuantityBase = 40
        });
        Assert.True(assigned.Ok, assigned.Error);
        var snapshot = locations.Get(TestData.Owner, productId);
        Assert.True(snapshot.Ok, snapshot.Error);
        Assert.Equal(100d, snapshot.Value!.TotalStockBase);
        Assert.Equal(60d, snapshot.Value.UnassignedStockBase);
        Assert.Equal(40d, snapshot.Value.AssignedStockBase);
        Assert.Equal(100d, BatchQuantity(test, productId));

        // The second operation is relocation between two existing bins, not opening stock.
        var moved = locations.Transfer(TestData.Owner, new StockLocationTransferInput
        {
            BatchId = batchId, SourceBinId = binIds[0], TargetBinId = binIds[1], QuantityBase = 15
        });
        Assert.True(moved.Ok, moved.Error);
        snapshot = locations.Get(TestData.Owner, productId);
        Assert.Equal(60d, snapshot.Value!.UnassignedStockBase);
        Assert.Equal(25d, snapshot.Value.Assignments.Single(row => row.BinId == binIds[0]).QtyBase);
        Assert.Equal(15d, snapshot.Value.Assignments.Single(row => row.BinId == binIds[1]).QtyBase);
        Assert.Equal(100d, BatchQuantity(test, productId));

        // An excessive transfer is refused and leaves the previous allocation untouched.
        var before = snapshot.Value.Assignments.Select(row => (row.BinId, row.QtyBase)).ToArray();
        var refused = locations.Transfer(TestData.Owner, new StockLocationTransferInput
        {
            BatchId = batchId, SourceBinId = binIds[0], TargetBinId = binIds[1], QuantityBase = 1000
        });
        Assert.False(refused.Ok);
        var after = locations.Get(TestData.Owner, productId).Value!;
        Assert.Equal(before, after.Assignments.Select(row => (row.BinId, row.QtyBase)).ToArray());
        Assert.Equal(100d, BatchQuantity(test, productId));
    }

    [Fact]
    public void LocationTransfer_RefreshesOpenRun_ButNotCompletedRun()
    {
        using var test = new TestDatabase();
        var productId = TestData.AddProduct(test, batchQty: 100, name: "Synthetic open audit location");
        var audit = new PhysicalAuditService(test.Database, test.Audit, test.Settings,
            TestData.Permissions(test), test.Log);
        Assert.True(audit.CreateCabinet(TestData.Owner, "Synthetic open audit cabinet", 1, 2).Ok);
        var cabinetId = test.Database.Read(connection => test.Database.QuerySingle<int>(connection,
            "SELECT id FROM physical_audit_cabinets WHERE name='Synthetic open audit cabinet';"));
        Assert.True(audit.EnsureBin(TestData.Owner, cabinetId, 1, 1).Ok);
        Assert.True(audit.EnsureBin(TestData.Owner, cabinetId, 1, 2).Ok);
        var binIds = test.Database.Read(connection => test.Database.Query<int>(connection,
            "SELECT id FROM physical_audit_bins ORDER BY id;"));
        var batchId = test.Database.Read(connection => test.Database.QuerySingle<int>(connection,
            "SELECT id FROM batches WHERE product_id=@productId;", new { productId }));
        var locations = Locations(test);
        Assert.True(locations.Transfer(TestData.Owner, new StockLocationTransferInput
        {
            BatchId = batchId, SourceBinId = 0, TargetBinId = binIds[0], QuantityBase = 40
        }).Ok);

        var run = audit.StartRun(TestData.Owner, new PhysicalAuditRunInput { RunDate = "2026-12-18" });
        Assert.True(run.Ok, run.Error);
        Assert.True(locations.Transfer(TestData.Owner, new StockLocationTransferInput
        {
            BatchId = batchId, SourceBinId = binIds[0], TargetBinId = binIds[1], QuantityBase = 15
        }).Ok);

        var openRows = ReadRunQuantities(test, run.Value!.Id);
        Assert.Equal(25d, openRows.Single(row => row.BinId == binIds[0]).BookQtyBase);
        Assert.Equal(15d, openRows.Single(row => row.BinId == binIds[1]).BookQtyBase);
        Assert.True(audit.CompleteRun(TestData.Owner, run.Value!.Id).Ok);
        var completedBefore = ReadRunQuantities(test, run.Value!.Id);

        // With no open run, this later relocation must not rewrite the completed evidence.
        Assert.True(locations.Transfer(TestData.Owner, new StockLocationTransferInput
        {
            BatchId = batchId, SourceBinId = binIds[0], TargetBinId = binIds[1], QuantityBase = 25
        }).Ok);
        Assert.Equal(completedBefore.Select(row => (row.BinId, row.BookQtyBase)).ToArray(),
            ReadRunQuantities(test, run.Value!.Id).Select(row => (row.BinId, row.BookQtyBase)).ToArray());
        Assert.Equal(100d, BatchQuantity(test, productId));
    }

    private static List<PhysicalAuditItem> ReadRunQuantities(TestDatabase test, int runId) =>
        test.Database.Read(connection => test.Database.Query<PhysicalAuditItem>(connection, @"
SELECT bin_id AS BinId,book_qty_base AS BookQtyBase
FROM physical_audit_run_items WHERE run_id=@runId ORDER BY bin_id;", new { runId })).ToList();

    [Fact]
    public void CatalogFilterAndSort_WorkTogether_AndNeverSoldIsExplicit()
    {
        using var test = new TestDatabase();
        var products = Products(test);
        var alpha = TestData.AddProduct(test, costPaisa: 10000, retailPaisa: 20000, batchQty: 5, name: "Alpha synthetic");
        var beta = TestData.AddProduct(test, costPaisa: 5000, retailPaisa: 10000, batchQty: 10, name: "Beta synthetic");
        var out = TestData.AddProduct(test, costPaisa: 1000, retailPaisa: 30000, batchQty: 0, name: "Out synthetic");
        var closed = TestData.AddProduct(test, batchQty: 0, name: "Closed synthetic");
        Execute(test, "UPDATE products SET active=0 WHERE id=@id;", new { id = closed });

        var page = products.CatalogDirectory(TestData.Owner,
            filter: ProductCatalogFilter.InStock,
            sortField: ProductSortField.RetailPrice,
            direction: ProductSortDirection.Descending,
            asOfDate: new DateTime(2026, 12, 18));
        Assert.True(page.Ok, page.Error);
        Assert.Equal(new[] { alpha, beta }, page.Value!.Items.Select(product => product.Id).ToArray());
        Assert.DoesNotContain(page.Value.Items, product => product.Id == out || product.Id == closed);

        var neverSold = products.CatalogDirectory(TestData.Owner,
            filter: ProductCatalogFilter.NeverSold,
            sortField: ProductSortField.Name,
            asOfDate: new DateTime(2026, 12, 18));
        Assert.True(neverSold.Ok, neverSold.Error);
        Assert.Contains(neverSold.Value!.Items, product => product.Id == beta && product.LastSoldLabel == "Never Sold");
        Assert.DoesNotContain(neverSold.Value.Items, product => product.Id == closed);

        var closedPage = products.CatalogDirectory(TestData.Owner,
            filter: ProductCatalogFilter.ClosedProducts,
            asOfDate: new DateTime(2026, 12, 18));
        Assert.True(closedPage.Ok, closedPage.Error);
        Assert.Equal(closed, Assert.Single(closedPage.Value!.Items).Id);
    }
}
