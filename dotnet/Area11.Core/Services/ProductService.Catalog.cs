using Area11.Core.Models;
using Area11.Core.Utils;
using System.Globalization;

namespace Area11.Core.Services;

/// <summary>
/// The owner's catalogue directory: search/facets first, then the independent stock filter and
/// the chosen sort. The ordinary counter search remains active-only and does not pay for these
/// directory projections.
/// </summary>
public sealed partial class ProductService
{
    private sealed class CatalogMetadataRow
    {
        public int Id { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
        public string? NearestExpiryDate { get; set; }
        public string? LastSoldDate { get; set; }
        public string? LastPurchaseDate { get; set; }
        public bool HasNearExpiry { get; set; }
        public bool HasExpired { get; set; }
        public double TotalSoldBase { get; set; }
        public double AssignedQtyBase { get; set; }
    }

    public ServiceResult<ProductSearchResult> CatalogDirectory(
        User? user,
        string? term = null,
        int? categoryId = null,
        int? companyId = null,
        bool lowStockOnly = false,
        string? strength = null,
        int? supplierId = null,
        ProductCatalogFilter filter = ProductCatalogFilter.AllProducts,
        ProductSortField sortField = ProductSortField.Name,
        ProductSortDirection direction = ProductSortDirection.Ascending,
        DateTime? asOfDate = null)
    {
        try
        {
            // All Products includes closed rows for a manager/owner. A cashier keeps the old
            // active-only catalogue; explicitly asking for Closed Products is refused by Search.
            var includeClosed = filter == ProductCatalogFilter.ClosedProducts
                || (filter == ProductCatalogFilter.AllProducts && user?.CanManage == true);
            var result = SearchSmart(user, term, categoryId, companyId, lowStockOnly, strength,
                supplierId, ProductReadPurpose.Catalog, includeClosed);
            if (!result.Ok || result.Value is null)
                return ServiceResult<ProductSearchResult>.Fail(result.Error ?? "The product list could not be loaded.");

            var answer = result.Value;
            var today = (asOfDate ?? TimeSource.Now).Date;
            var settings = _settings ?? new SettingsService(_db, _audit, _log, _permissions);
            var nearExpiry = today.AddDays(Math.Max(1, settings.ExpiryBands.Level3Days));
            EnrichDirectoryMetadata(answer.Items, today, nearExpiry);

            var filtered = answer.Items.Where(product => MatchesDirectoryFilter(product, filter)).ToList();
            answer.Items.Clear();
            answer.Items.AddRange(filtered);
            if (sortField == ProductSortField.MarginPercent && answer.Items.Any(product => !product.MarginKnown))
                return ServiceResult<ProductSearchResult>.Fail("Margin sorting requires View Purchase Cost and the main financial visibility switch.");

            var sorted = SortDirectory(answer.Items, sortField, direction);
            answer.Items.Clear();
            answer.Items.AddRange(sorted);
            return ServiceResult<ProductSearchResult>.Success(answer);
        }
        catch (ValidationException exception)
        {
            return ServiceResult<ProductSearchResult>.Fail(exception.Message);
        }
        catch (Exception exception)
        {
            _log.Error("The product catalogue directory could not be loaded.", exception);
            return ServiceResult<ProductSearchResult>.Fail("The product list could not be loaded.");
        }
    }

    private void EnrichDirectoryMetadata(List<Product> products, DateTime today, DateTime nearExpiry)
    {
        if (products.Count == 0) return;
        var ids = System.Text.Json.JsonSerializer.Serialize(products.Select(product => product.Id).Distinct().ToArray());
        using var connection = _db.Open();
        var rows = _db.Query<CatalogMetadataRow>(connection, @"
SELECT p.id AS Id, p.created_at AS CreatedAt,
       (SELECT MIN(COALESCE(NULLIF(b.expiry_date, ''), date(b.expiry_ym || '-01', '+1 month', '-1 day')))
        FROM batches b WHERE b.product_id=p.id AND b.active=1) AS NearestExpiryDate,
       (SELECT MAX(s.date) FROM sale_items si JOIN sales s ON s.id=si.sale_id
        WHERE si.product_id=p.id AND s.status NOT IN ('void','hold')) AS LastSoldDate,
       (SELECT MAX(pr.date) FROM purchase_items pi JOIN purchases pr ON pr.id=pi.purchase_id
        WHERE pi.product_id=p.id) AS LastPurchaseDate,
       EXISTS(SELECT 1 FROM batches b WHERE b.product_id=p.id AND b.active=1
              AND julianday(COALESCE(NULLIF(b.expiry_date, ''), date(b.expiry_ym || '-01', '+1 month', '-1 day')))
                  BETWEEN julianday(@today) AND julianday(@nearExpiry)) AS HasNearExpiry,
       EXISTS(SELECT 1 FROM batches b WHERE b.product_id=p.id AND b.active=1
              AND julianday(COALESCE(NULLIF(b.expiry_date, ''), date(b.expiry_ym || '-01', '+1 month', '-1 day')))
                  < julianday(@today)) AS HasExpired,
       (SELECT COALESCE(SUM(si.qty_base),0) FROM sale_items si JOIN sales s ON s.id=si.sale_id
        WHERE si.product_id=p.id AND s.status NOT IN ('void','hold')) AS TotalSoldBase,
       (SELECT COALESCE(SUM(l.assigned_qty_base),0) FROM physical_audit_locations l
        JOIN batches lb ON lb.id=l.batch_id AND lb.active=1
        WHERE lb.product_id=p.id AND l.active=1) AS AssignedQtyBase
FROM products p
WHERE p.id IN (SELECT value FROM json_each(@ids));",
            new { ids, today = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                nearExpiry = nearExpiry.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        var byId = rows.ToDictionary(row => row.Id);
        foreach (var product in products)
        {
            if (!byId.TryGetValue(product.Id, out var row)) continue;
            product.CreatedAt = row.CreatedAt;
            product.NearestExpiryDate = row.NearestExpiryDate;
            product.LastSoldDate = row.LastSoldDate;
            product.LastPurchaseDate = row.LastPurchaseDate;
            product.HasNearExpiry = row.HasNearExpiry;
            product.HasExpired = row.HasExpired;
            product.TotalSoldBase = row.TotalSoldBase;
            product.AssignedQtyBase = row.AssignedQtyBase;
        }
    }

    private static bool MatchesDirectoryFilter(Product product, ProductCatalogFilter filter)
    {
        const double tolerance = 0.0005d;
        return filter switch
        {
            ProductCatalogFilter.AllProducts => true,
            ProductCatalogFilter.InStock => product.Active && product.StockBase > tolerance,
            ProductCatalogFilter.OutOfStock => product.Active && product.StockBase <= tolerance,
            ProductCatalogFilter.LowStock => product.Active && product.StockBase > tolerance
                && product.StockBase <= product.ReorderLevel,
            ProductCatalogFilter.NearExpiry => product.Active && product.HasNearExpiry,
            ProductCatalogFilter.Expired => product.Active && product.HasExpired,
            ProductCatalogFilter.UnassignedLocation => product.Active && product.StockBase > tolerance
                && product.UnassignedQtyBase > tolerance,
            ProductCatalogFilter.NeverSold => product.Active && string.IsNullOrWhiteSpace(product.LastSoldDate),
            ProductCatalogFilter.ClosedProducts => !product.Active,
            _ => true
        };
    }

    private static IOrderedEnumerable<Product> SortDirectory(
        IEnumerable<Product> source,
        ProductSortField field,
        ProductSortDirection direction)
    {
        var items = source.ToList();
        var ascending = direction == ProductSortDirection.Ascending;
        IOrderedEnumerable<Product> ordered = field switch
        {
            ProductSortField.Name => ascending
                ? items.OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderByDescending(product => product.Name, StringComparer.OrdinalIgnoreCase),
            ProductSortField.RetailPrice => ascending
                ? items.OrderBy(product => product.RetailPaisa) : items.OrderByDescending(product => product.RetailPaisa),
            ProductSortField.MarginPercent => ascending
                ? items.OrderBy(product => product.MarginPercent) : items.OrderByDescending(product => product.MarginPercent),
            ProductSortField.StockQuantity => ascending
                ? items.OrderBy(product => product.StockBase) : items.OrderByDescending(product => product.StockBase),
            ProductSortField.TotalSoldQuantity => ascending
                ? items.OrderBy(product => product.TotalSoldBase) : items.OrderByDescending(product => product.TotalSoldBase),
            ProductSortField.DateAdded => SortDirectoryDate(items, product => ParseDirectoryDate(product.CreatedAt), ascending),
            ProductSortField.ExpiryDate => SortDirectoryDate(items, product => ParseDirectoryDate(product.NearestExpiryDate), ascending),
            ProductSortField.LastSoldDate => SortDirectoryDate(items, product => ParseDirectoryDate(product.LastSoldDate), ascending),
            ProductSortField.LastPurchaseDate => SortDirectoryDate(items, product => ParseDirectoryDate(product.LastPurchaseDate), ascending),
            _ => items.OrderBy(product => product.Name, StringComparer.OrdinalIgnoreCase)
        };
        return ordered.ThenBy(product => product.Name, StringComparer.OrdinalIgnoreCase).ThenBy(product => product.Id);
    }

    private static IOrderedEnumerable<Product> SortDirectoryDate(
        List<Product> items,
        Func<Product, DateTime?> key,
        bool ascending)
    {
        // Missing dates (Never Sold / no expiry / no purchase) stay at the bottom in both directions.
        var knownFirst = items.OrderBy(product => key(product) is null ? 1 : 0);
        return ascending ? knownFirst.ThenBy(key) : knownFirst.ThenByDescending(key);
    }

    private static DateTime? ParseDirectoryDate(string? value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
