using System.Globalization;

namespace Area11.Core.Models;

/// <summary>One app-wide rule for automatic physical location labels.</summary>
public static class PhysicalAuditLocationLabels
{
    public const string ColumnFirst = "column-first";
    public const string RowFirst = "row-first";
    public const string SettingKey = "audit.locationNameOrder";

    public static string NormalizeOrder(string? value) =>
        string.Equals(value?.Trim(), RowFirst, StringComparison.OrdinalIgnoreCase) ? RowFirst : ColumnFirst;

    public static bool IsValidOrder(string? value) =>
        string.Equals(value?.Trim(), ColumnFirst, StringComparison.OrdinalIgnoreCase)
        || string.Equals(value?.Trim(), RowFirst, StringComparison.OrdinalIgnoreCase);

    public static string DimensionName(int number, string? customName) =>
        string.IsNullOrWhiteSpace(customName)
            ? number.ToString(CultureInfo.InvariantCulture)
            : customName.Trim();

    /// <summary>A custom bin name is the complete label. Otherwise custom row/column names replace
    /// only their display token; the stable numeric coordinates never change.</summary>
    public static string Build(
        int rowNumber,
        int columnNumber,
        string? rowName = null,
        string? columnName = null,
        string? binName = null,
        string? order = null)
    {
        if (!string.IsNullOrWhiteSpace(binName)) return binName.Trim();
        var row = DimensionName(rowNumber, rowName);
        var column = DimensionName(columnNumber, columnName);
        return NormalizeOrder(order) == RowFirst
            ? row + "-" + column
            : column + "-" + row;
    }

    public static string FullLabel(string cabinetName, string locationLabel) =>
        (string.IsNullOrWhiteSpace(cabinetName) ? "Cabinet" : cabinetName.Trim())
        + " > " + locationLabel;

    public static string Legacy(int rowNumber, int columnNumber) =>
        "Column " + columnNumber.ToString(CultureInfo.InvariantCulture)
        + ", Row " + rowNumber.ToString(CultureInfo.InvariantCulture);
}
