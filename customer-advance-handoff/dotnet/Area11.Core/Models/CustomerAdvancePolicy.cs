using Area11.Core.Utils;

namespace Area11.Core.Models;

/// <summary>The one customer-level advance rule shared by POS and Customers → Collect.</summary>
public static class CustomerAdvancePolicy
{
    public const string LimitSettingKey = "customer.advanceLimitPaisa";
    public const long DefaultLimitPaisa = 500_000;
    public const string PaymentRefPrefix = "advance:";
    public const string SaleRefPrefix = "advance:sale:";
    public const string CollectionRefPrefix = "advance:collection:";

    /// <summary>Unused room under the customer-wide limit, after all currently held advances.</summary>
    public static long RemainingLimit(long limitPaisa, long outstandingAdvancePaisa)
    {
        var limit = Math.Max(0, limitPaisa);
        var outstanding = Math.Max(0, outstandingAdvancePaisa);
        return outstanding >= limit ? 0 : limit - outstanding;
    }

    /// <summary>
    /// Old databases can carry an advance as a negative opening/current khata. Keep counting that
    /// legacy amount toward the limit while new advances stay outside customers.balance_paisa.
    /// </summary>
    public static long AddLegacyBalance(long recordedAdvancePaisa, long storedBalancePaisa)
    {
        var recorded = Math.Max(0, recordedAdvancePaisa);
        if (storedBalancePaisa >= 0) return recorded;
        var legacy = storedBalancePaisa == long.MinValue ? long.MaxValue : -storedBalancePaisa;
        return recorded > long.MaxValue - legacy ? long.MaxValue : recorded + legacy;
    }

    public static bool IsAdvanceReference(string? reference) =>
        reference?.StartsWith(PaymentRefPrefix, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Recover the returned cash amount from the leading note marker written by Collect. The
    /// marker is stored in the existing payment note so no schema migration is needed.
    /// </summary>
    public static long ReturnedPaisaFromNote(string? note)
    {
        const string marker = "returned ";
        if (note is null || !note.StartsWith(marker, StringComparison.Ordinal)) return 0;
        var amountEnd = note.IndexOf(" of ", marker.Length, StringComparison.Ordinal);
        if (amountEnd <= marker.Length) return 0;

        var amountText = note[marker.Length..amountEnd];
        if (!Money.TryParse(amountText, out var rupees) || rupees < 0
            || rupees > long.MaxValue / 100m || decimal.Round(rupees, 2) != rupees)
            return 0;

        try { return Money.ToPaisa(rupees); }
        catch (OverflowException) { return 0; }
    }

    /// <summary>Leaves the cashier's note/origin after moving the return marker to its own receipt line.</summary>
    public static string? WithoutReturnedMarker(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return note;
        var clean = note.Trim();
        if (!clean.StartsWith("returned ", StringComparison.Ordinal)) return clean;
        var separator = clean.IndexOf(" | ", StringComparison.Ordinal);
        return separator < 0 ? string.Empty : clean[(separator + 3)..].Trim();
    }
}
