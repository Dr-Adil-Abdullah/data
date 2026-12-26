using Area11.Core.Data;
using Area11.Core.Models;
using Microsoft.Data.Sqlite;

namespace Area11.Core.Services;

/// <summary>A bill taking part in one customer's chronological khata replay.</summary>
internal sealed class CustomerSettlementBill
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Date { get; set; } = string.Empty;

    public long OriginalDuePaisa { get; set; }

    /// <summary>False until the replay reaches this bill, so an old receipt cannot see a future bill.</summary>
    public bool Started { get; internal set; }

    /// <summary>The part of this particular bill still owed after collections and its own returns.</summary>
    public long CreditRemainingPaisa { get; internal set; }
}

/// <summary>A customer-level collection, separately held advance, or a khata reduction for one return's bill.</summary>
internal sealed class CustomerSettlementEvent
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public string Date { get; set; } = string.Empty;

    public long AmountPaisa { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string? Ref { get; set; }

    public string? Note { get; set; }

    public int? SaleId { get; set; }

    public bool IsCollection => string.Equals(Kind, "collection", StringComparison.OrdinalIgnoreCase);

    public bool IsAdvance => string.Equals(Kind, "advance", StringComparison.OrdinalIgnoreCase);
}

internal sealed class CustomerSettlementHit
{
    public int? SaleId { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Date { get; set; } = string.Empty;

    public long PaidPaisa { get; set; }

    public long LeftPaisa { get; set; }

    public bool IsOpening { get; set; }
}

internal sealed class CustomerSettlementCollection
{
    public int PaymentId { get; set; }

    public long BalanceBeforePaisa { get; set; }

    public long ReceivedPaisa { get; set; }

    public long AdvancePaisa { get; set; }

    public long ReturnedPaisa { get; set; }

    public long BalanceAfterPaisa { get; set; }

    public List<CustomerSettlementHit> Hits { get; } = new();
}

internal sealed class CustomerSettlementSnapshot
{
    public List<CustomerSettlementBill> Bills { get; } = new();

    public long OpeningRemainingPaisa { get; internal set; }

    public long AdvanceRemainingPaisa { get; internal set; }

    public CustomerSettlementCollection? Collection { get; internal set; }

    public CustomerSettlementBill? Bill(int saleId) => Bills.FirstOrDefault(bill => bill.Id == saleId);
}

/// <summary>
/// The single chronological allocation rule used by bill-linked returns, recovery ageing and the
/// recovery slip (Spec 13.5, 15.2.1). A collection pays the oldest bill that exists **at that
/// moment**. An explicitly recorded advance is tracked separately and never silently applied to a
/// bill. A return is different: its khata part belongs to the bill printed on that return and can
/// never clear an older, unrelated bill.
///
/// Original sale rows and old return/payment rows are inputs only. The replay changes no history.
/// Bills enter the timeline on their own date, which also makes a reprint immune to later bills.
/// Carried-in khata has no invented bill date: dated bills are paid first and any remaining
/// collection then reduces the opening balance. Equal timestamps are deterministic: bills first,
/// then collections, then returns, with the row id breaking ties inside each kind.
/// </summary>
internal static class CustomerSettlementLedger
{
    public static CustomerSettlementSnapshot Read(Database db, SqliteConnection connection,
        int customerId, int? throughPaymentId = null)
    {
        var opening = db.QuerySingle<long>(connection,
            "SELECT IFNULL(opening_balance_paisa, 0) FROM customers WHERE id = @id;", new { id = customerId });

        var bills = db.Query<CustomerSettlementBill>(connection, @"
SELECT s.id AS id, s.customer_id AS customerId, s.code AS code, s.date AS date,
       s.due_paisa AS originalDuePaisa
FROM sales s
WHERE s.customer_id = @id AND s.status IN ('paid', 'partial', 'credit');", new { id = customerId });

        var events = db.Query<CustomerSettlementEvent>(connection, @"
SELECT customerId, id, date, amountPaisa, kind, saleId, ref, note FROM (
    SELECT p.customer_id AS customerId, p.id AS id, p.date AS date,
           p.amount_paisa AS amountPaisa,
           CASE WHEN p.ref LIKE @advancePrefix || '%' THEN 'advance' ELSE 'collection' END AS kind,
           NULL AS saleId, p.ref AS ref, p.note AS note
    FROM payments p
    WHERE p.customer_id = @id AND p.sale_id IS NULL AND p.purchase_id IS NULL
      AND p.provisional_return_id IS NULL AND p.amount_paisa > 0
    UNION ALL
    SELECT s.customer_id AS customerId, r.id AS id, r.date AS date,
           r.credit_reduced_paisa AS amountPaisa, 'return' AS kind, r.sale_id AS saleId, NULL AS ref, NULL AS note
    FROM sale_returns r
    JOIN sales s ON s.id = r.sale_id
    WHERE s.customer_id = @id AND r.credit_reduced_paisa > 0
);", new { id = customerId, advancePrefix = CustomerAdvancePolicy.PaymentRefPrefix });

        return Replay(bills, events, opening, throughPaymentId);
    }

    public static CustomerSettlementSnapshot Replay(IEnumerable<CustomerSettlementBill> bills,
        IEnumerable<CustomerSettlementEvent> events, long openingPaisa, int? throughPaymentId = null)
    {
        var snapshot = new CustomerSettlementSnapshot();
        snapshot.Bills.AddRange(bills);
        var allEvents = events.ToList();
        var byId = snapshot.Bills.ToDictionary(bill => bill.Id);
        var openingRemaining = Math.Max(0, openingPaisa);
        var advanceRemaining = openingPaisa < 0
            ? openingPaisa == long.MinValue ? long.MaxValue : -openingPaisa
            : 0;
        long separatelyHeldAdvance = 0;
        var linkedAdvance = throughPaymentId is int parentPaymentId
            ? allEvents.FirstOrDefault(item => item.IsAdvance && string.Equals(item.Ref,
                CustomerAdvancePolicy.CollectionRefPrefix + parentPaymentId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                StringComparison.Ordinal))
            : null;

        var timeline = snapshot.Bills.Select(bill => new TimelineRow
            {
                Date = bill.Date,
                KindOrder = 0,
                Id = bill.Id,
                Bill = bill
            })
            .Concat(allEvents.Select(item => new TimelineRow
            {
                Date = item.Date,
                // Customer collections and advances are ordered by payment id, preserving their
                // actual same-second sequence. Returns remain after money movements at a tie.
                KindOrder = item.IsCollection || item.IsAdvance ? 1 : 2,
                Id = item.Id,
                Event = item
            }))
            .OrderBy(row => row.Date, StringComparer.Ordinal)
            .ThenBy(row => row.KindOrder)
            .ThenBy(row => row.Id);

        long Balance() => openingRemaining
            + snapshot.Bills.Where(bill => bill.Started).Sum(bill => bill.CreditRemainingPaisa)
            - advanceRemaining;

        long ApplyToDebt(long amountPaisa, CustomerSettlementCollection? capture)
        {
            var left = Math.Max(0, amountPaisa);
            foreach (var bill in snapshot.Bills
                         .Where(bill => bill.Started && bill.CreditRemainingPaisa > 0)
                         .OrderBy(bill => bill.Date, StringComparer.Ordinal)
                         .ThenBy(bill => bill.Id))
            {
                if (left <= 0) break;
                var take = Math.Min(left, bill.CreditRemainingPaisa);
                bill.CreditRemainingPaisa -= take;
                left -= take;
                capture?.Hits.Add(new CustomerSettlementHit
                {
                    SaleId = bill.Id,
                    Code = bill.Code,
                    Date = bill.Date,
                    PaidPaisa = take,
                    LeftPaisa = bill.CreditRemainingPaisa
                });
            }

            if (left > 0 && openingRemaining > 0)
            {
                var take = Math.Min(left, openingRemaining);
                openingRemaining -= take;
                left -= take;
                capture?.Hits.Add(new CustomerSettlementHit
                {
                    Code = "OPENING",
                    PaidPaisa = take,
                    LeftPaisa = openingRemaining,
                    IsOpening = true
                });
            }
            return left;
        }

        foreach (var row in timeline)
        {
            if (row.Bill is not null)
            {
                var bill = row.Bill;
                bill.Started = true;
                var due = Math.Max(0, bill.OriginalDuePaisa);
                var usedAdvance = Math.Min(due, advanceRemaining);
                advanceRemaining -= usedAdvance;
                bill.CreditRemainingPaisa = due - usedAdvance;
                continue;
            }

            var item = row.Event!;
            if (item.IsCollection)
            {
                var capture = throughPaymentId == item.Id
                    ? new CustomerSettlementCollection
                    {
                        PaymentId = item.Id,
                        BalanceBeforePaisa = Balance(),
                        ReceivedPaisa = item.AmountPaisa,
                        ReturnedPaisa = CustomerAdvancePolicy.ReturnedPaisaFromNote(item.Note)
                    }
                    : null;
                ApplyToDebt(item.AmountPaisa, capture); // legacy unmarked excess is not an advance
                if (capture is not null)
                {
                    capture.BalanceAfterPaisa = Balance();
                    snapshot.Collection = capture;
                    if (linkedAdvance is null) break;
                }
                continue;
            }

            if (item.IsAdvance)
            {
                var amount = Math.Max(0, item.AmountPaisa);
                separatelyHeldAdvance = checked(separatelyHeldAdvance + amount);
                var captureAdvance = snapshot.Collection is not null && linkedAdvance?.Id == item.Id
                    ? snapshot.Collection
                    : throughPaymentId == item.Id
                        ? new CustomerSettlementCollection
                        {
                            PaymentId = item.Id,
                            BalanceBeforePaisa = Balance()
                        }
                        : null;
                if (captureAdvance is not null)
                {
                    captureAdvance.AdvancePaisa = amount;
                    captureAdvance.ReceivedPaisa = checked(captureAdvance.ReceivedPaisa + amount);
                    captureAdvance.BalanceAfterPaisa = Balance();
                    snapshot.Collection = captureAdvance;
                    if (linkedAdvance?.Id == item.Id)
                        break; // include this receipt's paired advance, but no later customer history
                    if (throughPaymentId == item.Id)
                        break; // a receipt consisting entirely of an advance moves no khata debt
                }
                continue;
            }

            if (item.SaleId is int saleId && byId.TryGetValue(saleId, out var returnedBill))
            {
                // A malformed old timestamp must not silently detach the return from its bill.
                if (!returnedBill.Started)
                {
                    returnedBill.Started = true;
                    var due = Math.Max(0, returnedBill.OriginalDuePaisa);
                    var usedAdvance = Math.Min(due, advanceRemaining);
                    advanceRemaining -= usedAdvance;
                    returnedBill.CreditRemainingPaisa = due - usedAdvance;
                }
                returnedBill.CreditRemainingPaisa = Math.Max(0,
                    returnedBill.CreditRemainingPaisa - Math.Max(0, item.AmountPaisa));
            }
        }

        snapshot.OpeningRemainingPaisa = openingRemaining;
        snapshot.AdvanceRemainingPaisa = checked(advanceRemaining + separatelyHeldAdvance);
        return snapshot;
    }

    private sealed class TimelineRow
    {
        public string Date { get; set; } = string.Empty;

        public int KindOrder { get; set; }

        public int Id { get; set; }

        public CustomerSettlementBill? Bill { get; set; }

        public CustomerSettlementEvent? Event { get; set; }
    }
}
