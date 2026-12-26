using System.Globalization;
using Area11.Core.Data;
using Area11.Core.Models;
using Area11.Core.Utils;
using Microsoft.Data.Sqlite;

namespace Area11.Core.Services;

/// <summary>
/// The customer's khata book (Spec 17.3, 13.5, 5.1.11, F-27).
///
/// The owner's rule for the whole account is one sentence: **the balance changes only through bills,
/// payments and returns - never by hand.** This service therefore does two jobs:
///
///   1. it writes the one movement a person makes by hand - money received at the counter - and
///   2. it re-derives the balance from the history every time the page opens, so a balance that no
///      longer matches its own history is shown in red instead of being quietly trusted.
///
/// The running balance is rebuilt with the *same* rules the app used when it wrote each row: a
/// credit bill adds, a collection subtracts only what is owed, any excess is returned unless an
/// explicit separate advance is selected, and a return subtracts but never below zero (`MAX(0, ...)`
/// in ReturnService). An advance is shown and limited separately; it never makes khata negative.
///
/// Loyalty: points are earned on the bill total when `loyalty.enabled` is on, stars are 1-5, and the
/// fifth star makes a Normal customer VIP (`loyalty.vipThreshold`). Stars are only ever raised -
/// nobody's status is taken away by a return.
/// </summary>
public sealed class CustomerLedgerService
{
    public const int MaxStars = 5;

    private readonly Database _db;
    private readonly AuditService _audit;
    private readonly SettingsService _settings;
    private readonly PermissionService _permissions;
    private readonly LogService _log;

    public CustomerLedgerService(
        Database db,
        AuditService audit,
        SettingsService settings,
        PermissionService permissions,
        LogService log)
    {
        _db = db;
        _audit = audit;
        _settings = settings;
        _permissions = permissions;
        _log = log;
    }

    /// <summary>Collection methods the counter may use. "credit" is never one of them.</summary>
    public static readonly string[] CollectionMethods = { "cash", "online", "card" };

    /// <summary>Current Customers access and independent profit visibility; not a session token.</summary>
    public ServiceResult<bool> CheckAccess(User? user)
    {
        try
        {
            using var connection = _db.Open();
            var reader = LedgerReadAccess.Require(_db, connection, _permissions, user, Modules.Customers);
            return ServiceResult<bool>.Success(ProfitPolicy.CanSee(_permissions, _settings, reader));
        }
        catch (Exception) { return ServiceResult<bool>.Fail("Current Customer access could not be confirmed."); }
    }

    /// <summary>The customer list: search by name or phone, optional "only with udhaar".</summary>
    public ServiceResult<List<CustomerSummary>> List(User? user, string? search = null, bool onlyCredit = false)
    {
        try
        {
            var term = (search ?? string.Empty).Trim();

            using var connection = _db.Open();
            var reader = LedgerReadAccess.Require(_db, connection, _permissions, user, Modules.Customers);

            // Every sum is CAST to INTEGER: `qty_base` is REAL (a strip can be half a box), so SUM
            // returns a floating point number, and a floating paisa must never reach a rupee field.
            // The search pattern is a parameter named `pattern`, not one named `like` - a keyword is
            // a poor name for a value, and one reader once mistook it for the operator.
            var rows = _db.Query<CustomerSummary>(connection, @"
SELECT c.id AS id, c.name AS name, c.phone AS phone, c.category AS category,
       c.credit_limit_paisa AS creditLimitPaisa, c.balance_paisa AS balancePaisa,
       IFNULL(c.opening_balance_paisa, 0) AS openingPaisa,
       IFNULL((SELECT SUM(p.amount_paisa) FROM payments p
               WHERE p.customer_id = c.id AND p.sale_id IS NULL AND p.purchase_id IS NULL
                 AND p.provisional_return_id IS NULL AND p.amount_paisa > 0
                 AND p.ref LIKE @advancePrefix || '%'), 0) AS advancePaisa,
       c.loyalty_points AS loyaltyPoints, IFNULL(c.stars, 1) AS stars,
       (SELECT COUNT(1) FROM sales s WHERE s.customer_id = c.id AND s.status IN ('paid','partial','credit')) AS billsCount,
       CAST(IFNULL((SELECT SUM(s.total_paisa) FROM sales s
               WHERE s.customer_id = c.id AND s.status IN ('paid','partial','credit')), 0) AS INTEGER) AS lifetimePaisa,
       CAST(IFNULL((SELECT SUM(si.line_total_paisa - si.qty_base * si.cost_paisa_at_sale)
               FROM sale_items si JOIN sales s ON s.id = si.sale_id
               WHERE s.customer_id = c.id AND s.status IN ('paid','partial','credit')), 0)
            - IFNULL((SELECT SUM(es.extra_discount_paisa) FROM sales es
               WHERE es.customer_id = c.id AND es.status IN ('paid','partial','credit')), 0) AS INTEGER) AS profitPaisa,
       CAST(IFNULL((SELECT SUM(r.refund_paisa) FROM sale_returns r
               JOIN sales rs ON rs.id = r.sale_id WHERE rs.customer_id = c.id), 0) AS INTEGER) AS returnsPaisa,
       (SELECT MAX(s.date) FROM sales s WHERE s.customer_id = c.id) AS lastBillDate
FROM customers c
WHERE c.active = 1
  AND (@term = '' OR c.name LIKE @pattern OR IFNULL(c.phone, '') LIKE @pattern)
  AND (@onlyCredit = 0 OR c.balance_paisa > 0)
ORDER BY c.balance_paisa DESC, c.name COLLATE NOCASE;",
                new
                {
                    term,
                    pattern = "%" + term + "%",
                    onlyCredit = onlyCredit ? 1 : 0,
                    advancePrefix = CustomerAdvancePolicy.PaymentRefPrefix
                });

            var canSeeProfit = ProfitPolicy.CanSee(_permissions, _settings, reader);
            var advanceLimit = Math.Max(0, _settings.GetLong(CustomerAdvancePolicy.LimitSettingKey,
                CustomerAdvancePolicy.DefaultLimitPaisa));
            foreach (var row in rows)
            {
                row.AdvancePaisa = CustomerAdvancePolicy.AddLegacyBalance(row.AdvancePaisa, row.BalancePaisa);
                row.AdvanceLimitPaisa = advanceLimit;
                row.Stars = StarsFor(row.LoyaltyPoints, _settings.GetInt("loyalty.vipThreshold", 500));
                row.ProfitKnown = canSeeProfit;
                if (!canSeeProfit) row.ProfitPaisa = 0;
            }

            return ServiceResult<List<CustomerSummary>>.Success(rows);
        }
        catch (ValidationException exception)
        {
            return ServiceResult<List<CustomerSummary>>.Fail(exception.Message);
        }
        catch (Exception exception)
        {
            _log.Error("The customer list could not be loaded.", exception);

            return ServiceResult<List<CustomerSummary>>.Fail("The customers could not be loaded. Refresh and try again.");
        }
    }

    /// <summary>The whole page: the numbers, every movement, and the balance check.</summary>
    public ServiceResult<CustomerPage> Page(User? user, int customerId)
    {
        try
        {
            return _db.Snapshot(connection =>
            {
            var reader = LedgerReadAccess.Require(_db, connection, _permissions, user, Modules.Customers);

            var summary = _db.QuerySingle<CustomerSummary>(connection, @"
SELECT c.id AS id, c.name AS name, c.phone AS phone, c.category AS category,
       c.credit_limit_paisa AS creditLimitPaisa, c.balance_paisa AS balancePaisa,
       IFNULL(c.opening_balance_paisa, 0) AS openingPaisa,
       IFNULL((SELECT SUM(p.amount_paisa) FROM payments p
               WHERE p.customer_id = c.id AND p.sale_id IS NULL AND p.purchase_id IS NULL
                 AND p.provisional_return_id IS NULL AND p.amount_paisa > 0
                 AND p.ref LIKE @advancePrefix || '%'), 0) AS advancePaisa,
       c.loyalty_points AS loyaltyPoints, IFNULL(c.stars, 1) AS stars,
       (SELECT COUNT(1) FROM sales s WHERE s.customer_id = c.id AND s.status IN ('paid','partial','credit')) AS billsCount,
       CAST(IFNULL((SELECT SUM(s.total_paisa) FROM sales s
               WHERE s.customer_id = c.id AND s.status IN ('paid','partial','credit')), 0) AS INTEGER) AS lifetimePaisa,
       CAST(IFNULL((SELECT SUM(si.line_total_paisa - si.qty_base * si.cost_paisa_at_sale)
               FROM sale_items si JOIN sales s ON s.id = si.sale_id
               WHERE s.customer_id = c.id AND s.status IN ('paid','partial','credit')), 0)
            - IFNULL((SELECT SUM(es.extra_discount_paisa) FROM sales es
               WHERE es.customer_id = c.id AND es.status IN ('paid','partial','credit')), 0) AS INTEGER) AS profitPaisa,
       CAST(IFNULL((SELECT SUM(r.refund_paisa) FROM sale_returns r
               JOIN sales rs ON rs.id = r.sale_id WHERE rs.customer_id = c.id), 0) AS INTEGER) AS returnsPaisa,
       (SELECT MAX(s.date) FROM sales s WHERE s.customer_id = c.id) AS lastBillDate
FROM customers c WHERE c.id = @id;", new
            {
                id = customerId,
                advancePrefix = CustomerAdvancePolicy.PaymentRefPrefix
            });

            if (summary is null)
            {
                return ServiceResult<CustomerPage>.Fail("That customer was not found.");
            }

            summary.AdvancePaisa = CustomerAdvancePolicy.AddLegacyBalance(summary.AdvancePaisa, summary.BalancePaisa);
            summary.AdvanceLimitPaisa = Math.Max(0, _settings.GetLong(CustomerAdvancePolicy.LimitSettingKey,
                CustomerAdvancePolicy.DefaultLimitPaisa));
            summary.Stars = StarsFor(summary.LoyaltyPoints, _settings.GetInt("loyalty.vipThreshold", 500));
            summary.ProfitKnown = ProfitPolicy.CanSee(_permissions, _settings, reader);
            if (!summary.ProfitKnown) summary.ProfitPaisa = 0;

            var movements = ReadMovements(connection, customerId);

            var page = new CustomerPage
            {
                Summary = summary,
                StoredPaisa = summary.BalancePaisa
            };

            // The khata does not begin at the first bill: a shop that moved to Area11 brought its
            // udhaar with it (F-37, migration 020). This line is that carried balance, and it is
            // counted - the same way the supplier page counts its opening - so the running total
            // and "Books match" stay true from the first day.
            var running = summary.OpeningPaisa;

            if (summary.OpeningPaisa != 0)
            {
                page.Lines.Add(new LedgerLine
                {
                    Date = string.Empty,
                    Kind = "opening",
                    Code = "OPEN",
                    Description = summary.OpeningPaisa < 0 ? "Advance carried into Area11" : "Udhaar carried into Area11",
                    DebitPaisa = summary.OpeningPaisa > 0 ? summary.OpeningPaisa : 0,
                    CreditPaisa = summary.OpeningPaisa < 0
                        ? summary.OpeningPaisa == long.MinValue ? long.MaxValue : -summary.OpeningPaisa
                        : 0,
                    RunningPaisa = running
                });
            }

            foreach (var movement in movements)
            {
                running += movement.DebitPaisa;
                running -= movement.CreditPaisa;

                // The same clamp ReturnService applies, and the same refusal Collect applies.
                if (running < 0 && movement.Kind == "return")
                {
                    running = 0;
                }

                movement.RunningPaisa = running;
                page.Lines.Add(movement);
            }

            page.ExpectedPaisa = running;

            return ServiceResult<CustomerPage>.Success(page);
            });
        }
        catch (ValidationException exception)
        {
            return ServiceResult<CustomerPage>.Fail(exception.Message);
        }
        catch (Exception exception)
        {
            _log.Error("The page of customer " + customerId + " could not be loaded.", exception);
            return ServiceResult<CustomerPage>.Fail(
                "The customer's account could not be loaded. Refresh and try again.");
        }
    }

    /// <summary>
    /// Receives money against the customer's khata. Debt is paid first; any excess is returned in
    /// full unless the caller explicitly supplies an advance amount. An advance is another customer
    /// payment row (never a sale payment), limited by the customer's remaining Settings allowance.
    /// </summary>
    public ServiceResult<CollectionResult> Collect(User? user, int customerId, long amountPaisa, string? method,
        string? note, long advancePaisa = 0)
    {
        var outcome = new TransactionOutcome();
        if (amountPaisa <= 0 || advancePaisa < 0)
        {
            return new ServiceResult<CollectionResult>
            {
                Error = amountPaisa <= 0 ? "The amount must be more than zero." : "The advance amount cannot be negative.",
                NoCommitConfirmed = true
            };
        }

        var cleanMethod = (method ?? "cash").Trim().ToLowerInvariant();
        if (Array.IndexOf(CollectionMethods, cleanMethod) < 0)
        {
            return new ServiceResult<CollectionResult> { Error = "Choose cash, online or card. Credit is not a way of receiving money.", NoCommitConfirmed = true };
        }

        try
        {
            return _db.Tx(connection =>
            {
                var reader = LedgerReadAccess.Require(_db, connection, _permissions, user, Modules.Customers);
                var customer = _db.QuerySingle<BalanceRow>(connection,
                    "SELECT id, name, balance_paisa AS balancePaisa FROM customers WHERE id = @id AND active = 1;",
                    new { id = customerId })
                    ?? throw new ValidationException("That customer was not found.");

                var currentAdvance = ReadAdvancePaisa(connection, customer.Id, customer.BalancePaisa);
                var debt = Math.Max(0, customer.BalancePaisa);
                var collected = Math.Min(amountPaisa, debt);
                var overpayment = amountPaisa - collected;
                var limit = Math.Max(0, _settings.GetLong(CustomerAdvancePolicy.LimitSettingKey,
                    CustomerAdvancePolicy.DefaultLimitPaisa));
                var maximumAdvance = Math.Min(overpayment,
                    CustomerAdvancePolicy.RemainingLimit(limit, currentAdvance));
                // A cashier may enter more than the remaining room; only what fits is kept and every
                // other paisa is returned. With advancePaisa=0 the whole overpayment is returned.
                var advance = Math.Min(advancePaisa, maximumAdvance);
                var returned = amountPaisa - collected - advance;

                if (collected == 0 && advance == 0)
                {
                    throw new ValidationException(customer.Name
                        + " has no khata debt (the khata is clear), and no advance was selected or the limit is full. Return "
                        + Money.Format(amountPaisa) + "; nothing was recorded.");
                }

                var stamp = Clock.Now();
                var cleanNote = string.IsNullOrWhiteSpace(note) ? "Khata collection" : note!.Trim();
                // Put the cash the customer gets back first so even a narrow, hard-cut thermal
                // receipt shows it before an optional long cashier note.
                var returnNote = returned > 0
                    ? "returned " + Money.Format(returned) + " of " + Money.Format(amountPaisa) + " received"
                    : string.Empty;
                var collectionNote = returnNote.Length > 0 ? returnNote + " | " + cleanNote : cleanNote;
                var collectionPaymentId = 0;
                var advancePaymentId = 0;
                var balanceAfterCollection = customer.BalancePaisa - collected;
                var newBalance = balanceAfterCollection;

                if (collected > 0)
                {
                    _db.Execute(connection, @"
INSERT INTO payments(date, method, amount_paisa, customer_id, user_id, note)
VALUES(@at, @method, @amount, @customerId, @userId, @note);",
                        new
                        {
                            at = stamp,
                            method = cleanMethod,
                            amount = collected,
                            customerId,
                            userId = reader.Id,
                            note = collectionNote
                        });
                    collectionPaymentId = (int)_db.NextId(connection);
                }

                if (advance > 0)
                {
                    var advanceReference = CustomerAdvancePolicy.CollectionRefPrefix
                        + (collectionPaymentId > 0
                            ? collectionPaymentId.ToString(CultureInfo.InvariantCulture)
                            : "pending");
                    var advanceOrigin = collectionPaymentId > 0
                        ? "Advance from collection PAY-" + collectionPaymentId.ToString("D4", CultureInfo.InvariantCulture)
                        : "Customer advance received";
                    var advanceNote = returnNote.Length > 0 ? returnNote + " | " + advanceOrigin : advanceOrigin;
                    if (!string.IsNullOrWhiteSpace(note)) advanceNote += " - " + note!.Trim();

                    _db.Execute(connection, @"
INSERT INTO payments(date, method, amount_paisa, ref, customer_id, user_id, note)
VALUES(@at, @method, @amount, @ref, @customerId, @userId, @note);",
                        new
                        {
                            at = stamp,
                            method = cleanMethod,
                            amount = advance,
                            @ref = advanceReference,
                            customerId,
                            userId = reader.Id,
                            note = advanceNote
                        });
                    advancePaymentId = (int)_db.NextId(connection);

                    if (collectionPaymentId <= 0)
                    {
                        advanceReference = CustomerAdvancePolicy.CollectionRefPrefix
                            + advancePaymentId.ToString(CultureInfo.InvariantCulture);
                        _db.Execute(connection, "UPDATE payments SET ref = @ref WHERE id = @id;",
                            new { @ref = advanceReference, id = advancePaymentId });
                    }

                }

                if (collected > 0)
                {
                    _db.Execute(connection, "UPDATE customers SET balance_paisa = @balance WHERE id = @id;",
                        new { balance = balanceAfterCollection, id = customerId });
                }

                if (collected > 0)
                {
                    _audit.Record(connection, reader, "Customers", "customer_collect", "customers", customerId.ToString(),
                        oldValue: customer.BalancePaisa.ToString(CultureInfo.InvariantCulture),
                        newValue: balanceAfterCollection.ToString(CultureInfo.InvariantCulture),
                        details: cleanMethod + " " + Money.Format(collected) + " - " + cleanNote
                                 + (returned > 0 ? "; excess returned " + Money.Format(returned) : string.Empty));
                }

                if (advance > 0)
                {
                    _audit.Record(connection, reader, "Customers", "customer_advance", "payments",
                        advancePaymentId.ToString(CultureInfo.InvariantCulture),
                        oldValue: currentAdvance.ToString(CultureInfo.InvariantCulture),
                        newValue: checked(currentAdvance + advance).ToString(CultureInfo.InvariantCulture),
                        details: cleanMethod + " " + Money.Format(advance) + " kept; limit " + Money.Format(limit)
                                 + (returned > 0 ? "; excess returned " + Money.Format(returned) : string.Empty));
                }

                var receiptPaymentId = collectionPaymentId > 0 ? collectionPaymentId : advancePaymentId;
                var code = collectionPaymentId > 0
                    ? "PAY-" + collectionPaymentId.ToString("D4", CultureInfo.InvariantCulture)
                    : "ADV-PAY-" + advancePaymentId.ToString("D4", CultureInfo.InvariantCulture);

                return ServiceResult<CollectionResult>.Success(new CollectionResult
                {
                    PaymentId = receiptPaymentId,
                    AmountPaisa = collected,
                    ReceivedPaisa = amountPaisa,
                    AdvancePaisa = advance,
                    ReturnedPaisa = returned,
                    NewBalancePaisa = newBalance,
                    Code = code
                });
            }, outcome);
        }
        catch (ValidationException exception)
        {
            return new ServiceResult<CollectionResult> { Error = outcome.NoCommitConfirmed ? exception.Message
                : "The collection outcome is unconfirmed. Verify payment history, account and drawer before retrying.",
                NoCommitConfirmed = outcome.NoCommitConfirmed };
        }
        catch (Exception exception)
        {
            _log.Error("A customer collection for " + customerId + " could not be saved.", exception);
            return new ServiceResult<CollectionResult> { Error = outcome.NoCommitConfirmed
                ? "The collection was not recorded. Refresh before retrying."
                : "The collection outcome is unconfirmed. Verify payment history, account and drawer before retrying.",
                NoCommitConfirmed = outcome.NoCommitConfirmed };
        }
    }

    private long ReadAdvancePaisa(SqliteConnection connection, int customerId, long storedBalancePaisa)
    {
        var recorded = _db.QuerySingle<long>(connection, @"
SELECT IFNULL(SUM(p.amount_paisa), 0)
FROM payments p
WHERE p.customer_id = @id AND p.sale_id IS NULL AND p.purchase_id IS NULL
  AND p.provisional_return_id IS NULL AND p.amount_paisa > 0
  AND p.ref LIKE @advancePrefix || '%';",
            new { id = customerId, advancePrefix = CustomerAdvancePolicy.PaymentRefPrefix });
        return CustomerAdvancePolicy.AddLegacyBalance(recorded, storedBalancePaisa);
    }

    /// <summary>
    /// The paper the customer takes home: every movement and the closing balance. Printed by the same
    /// 58 / 80 mm pipeline as every other slip, so the shop needs no second printer.
    /// </summary>
    public ServiceResult<ReceiptDocument> Statement(User? user, int customerId) => Statement(user, customerId, null);

    /// <summary>
    /// The month's paper (F-49): the movements of **one month** between an opening and a closing
    /// balance. `month` is written `2026-10`; empty or null keeps the old behaviour - every movement.
    ///
    /// The opening balance is the running balance of the last line **before** the month (or the
    /// carried balance when there is none), so the paper needs no stored snapshot and can never drift
    /// from the khata. Profit is deliberately absent: the customer's copy is not the owner's report
    /// (F-44 puts lifetime profit behind the owner's permission).
    /// </summary>
    public ServiceResult<ReceiptDocument> Statement(User? user, int customerId, string? month)
    {
        var cleanMonth = NormalizeMonth(month);

        if (!string.IsNullOrWhiteSpace(month) && cleanMonth is null)
        {
            return ServiceResult<ReceiptDocument>.Fail(
                "Write the month as 2026-10 (four-digit year, a dash, two-digit month). Nothing was printed.");
        }

        var page = Page(user, customerId);

        if (!page.Ok || page.Value is null)
        {
            return ServiceResult<ReceiptDocument>.Fail(page.Error ?? "The statement could not be prepared.");
        }

        var data = page.Value;
        var width = _settings.GetInt("printer.width", 58) >= 80 ? 48 : 32;

        var openingBalance = data.Summary.OpeningPaisa;
        var shown = data.Lines;

        if (cleanMonth is not null)
        {
            var earlier = data.Lines
                .Where(line => line.Date.Length >= 7 && string.CompareOrdinal(line.Date, cleanMonth) < 0)
                .ToList();

            openingBalance = earlier.Count == 0 ? data.Summary.OpeningPaisa : earlier[^1].RunningPaisa;

            shown = data.Lines
                .Where(line => line.Date.StartsWith(cleanMonth, StringComparison.Ordinal))
                .ToList();
        }

        var closingBalance = shown.Count == 0 ? openingBalance : shown[^1].RunningPaisa;
        var monthTitle = cleanMonth is null
            ? string.Empty
            : new DateTime(int.Parse(cleanMonth[..4], CultureInfo.InvariantCulture),
                int.Parse(cleanMonth[5..], CultureInfo.InvariantCulture), 1)
                .ToString("MMMM yyyy", CultureInfo.InvariantCulture);

        var document = new ReceiptDocument
        {
            Title = cleanMonth is null ? "Statement " + data.Summary.Name : "Statement " + monthTitle,
            Width = width,
            AutoCut = _settings.GetBool("printer.autoCut", true),
            Copies = 1
        };

        void Add(string text, ReceiptAlign align = ReceiptAlign.Left, bool bold = false, bool big = false) =>
            document.Lines.Add(new ReceiptLine(ReceiptService.Fit(text, width), align, bold, big));

        void Pair(string left, string right, bool bold = false) =>
            document.Lines.Add(new ReceiptLine(ReceiptService.TwoColumns(left, right, width), ReceiptAlign.Left, bold));

        var shop = _settings.GetString("store.name");
        Add(string.IsNullOrWhiteSpace(shop) ? "Area11" : shop, ReceiptAlign.Center, bold: true);
        document.Lines.Add(ReceiptLine.Sep(width));
        Add(cleanMonth is null ? "CUSTOMER STATEMENT" : "MONTHLY STATEMENT", ReceiptAlign.Center, bold: true, big: true);

        Add(data.Summary.Name, bold: true);
        Pair(data.Summary.PhoneLabel, data.Summary.CategoryLabel);
        Pair("Bills: " + data.Summary.BillsCount, "Stars: " + data.Summary.StarsLabel);

        if (cleanMonth is not null)
        {
            Pair("MONTH", monthTitle);
        }

        document.Lines.Add(ReceiptLine.Sep(width));

        if (cleanMonth is not null)
        {
            Pair("OPENING BALANCE", Money.Fixed(openingBalance), bold: true);
        }

        foreach (var line in shown)
        {
            if (line.AdvancePaisa > 0)
            {
                Pair(line.SlipDate, "ADV +" + Money.Fixed(line.AdvancePaisa));
                Add("  " + ReceiptService.Fit(line.Code + " " + line.Description + " (separate from udhaar)", width - 2));
                continue;
            }

            var amount = line.DebitPaisa > 0
                ? "+" + Money.Fixed(line.DebitPaisa)
                : line.CreditPaisa > 0 ? "-" + Money.Fixed(line.CreditPaisa) : "-";

            Pair(line.SlipDate, amount + "  = " + Money.Fixed(line.RunningPaisa));
            Add("  " + ReceiptService.Fit(line.Code + " " + line.Description, width - 2));
        }

        document.Lines.Add(ReceiptLine.Sep(width));

        if (cleanMonth is null)
        {
            Pair("TOTAL UDHAAR", Money.Fixed(data.StoredPaisa), bold: true);
            Pair("ADVANCE HELD", Money.Fixed(data.Summary.AdvancePaisa), bold: true);
            Pair("Advance room", Money.Fixed(data.Summary.AdvanceRoomPaisa));
            Pair("Lifetime purchases", Money.Fixed(data.Summary.LifetimePaisa));
        }
        else
        {
            Pair("CLOSING BALANCE", Money.Fixed(closingBalance), bold: true);
            Pair("Advance added this month", Money.Fixed(shown.Sum(line => line.AdvancePaisa)));
            Pair("Advance held today", Money.Fixed(data.Summary.AdvancePaisa));

            if (closingBalance != data.StoredPaisa)
            {
                Pair("Khata today", Money.Fixed(data.StoredPaisa));
            }
        }

        if (!data.BooksMatch)
        {
            Add("NOTE: the khata does not match its history.", ReceiptAlign.Center, bold: true);
        }

        document.Lines.Add(ReceiptLine.Sep(width));
        Add("Received by: ______________");
        Add("Signature");
        document.Lines.Add(ReceiptLine.Sep(width));

        var footer = _settings.GetString("store.footerNote");
        if (!string.IsNullOrWhiteSpace(footer))
        {
            Add(footer, ReceiptAlign.Center);
        }

        return ServiceResult<ReceiptDocument>.Success(document);
    }

    /// <summary>
    /// The slip for money received (F-49, Spec 13.5 / 14.2): `PAY-nnnn`, who paid, how, and - the two
    /// numbers the customer checks - the udhaar before and after **this** receipt.
    ///
    /// The "after" figure is replayed from the ledger at this payment's place in history, never taken
    /// from today's stored balance: a receipt reprinted next month must still show what it showed on
    /// the day. The "before" figure is that plus the amount received, because a collection moves the
    /// khata by exactly its own amount.
    /// </summary>
    /// <summary>
    /// Portion 11: one bulk job for several picked customers. Full statements only (the month
    /// statement stays a single print); every customer must build or none does. The summary
    /// lists name, phone and balance for the a4_list format.
    /// </summary>
    public ServiceResult<BulkPrintJob> BuildBulkStatements(User? user, IReadOnlyList<int> ids)
    {
        var clean = ids.Where(id => id > 0).Distinct().OrderBy(id => id).ToList();
        if (clean.Count == 0)
        {
            return ServiceResult<BulkPrintJob>.Fail("Pick at least one customer first.");
        }

        try
        {
            var documents = new List<ReceiptDocument>();
            var summaries = new List<CustomerSummary>();
            foreach (var id in clean)
            {
                var page = Page(user, id);
                if (!page.Ok || page.Value is null)
                {
                    return ServiceResult<BulkPrintJob>.Fail(
                        "Customer " + id + " could not be prepared; nothing was printed.");
                }

                var built = Statement(user, id);
                if (!built.Ok || built.Value is null)
                {
                    return ServiceResult<BulkPrintJob>.Fail(
                        "Customer " + id + " could not be prepared; nothing was printed.");
                }

                documents.Add(built.Value);
                summaries.Add(page.Value.Summary);
            }

            var width = ReceiptService.ColumnsForMillimetres(_settings.GetInt("printer.width", 58));
            var summary = new ReceiptDocument
            {
                Title = "Customers (" + summaries.Count + ")",
                Width = width,
                AutoCut = _settings.GetBool("printer.autoCut", true),
                Copies = 1
            };
            summary.Lines.Add(new ReceiptLine(ReceiptService.Fit("CUSTOMERS (" + summaries.Count + ")", width), ReceiptAlign.Center, bold: true));
            summary.Lines.Add(ReceiptLine.Sep(width));
            foreach (var row in summaries)
            {
                summary.Lines.Add(new ReceiptLine(ReceiptService.Fit(row.Name, width), ReceiptAlign.Left, bold: true));
                summary.Lines.Add(new ReceiptLine(ReceiptService.TwoColumns(
                    (row.Phone ?? string.Empty).Trim(), Money.Format(row.BalancePaisa), width)));
            }

            summary.Lines.Add(ReceiptLine.Sep(width));
            summary.Lines.Add(new ReceiptLine(
                ReceiptService.TwoColumns("TOTAL OWED", Money.Format(summaries.Sum(row => row.BalancePaisa)), width),
                ReceiptAlign.Left, bold: true));

            return ServiceResult<BulkPrintJob>.Success(new BulkPrintJob
            {
                Title = "Customers (" + summaries.Count + ")",
                Documents = documents,
                Summary = summary
            });
        }
        catch (Exception exception)
        {
            _log.Error("The bulk statements could not be prepared.", exception);
            return ServiceResult<BulkPrintJob>.Fail("The bulk statements could not be prepared. Check current Customer access and try again.");
        }
    }

    public ServiceResult<ReceiptDocument> PaymentReceipt(User? user, int paymentId)
    {
        try
        {
            using var connection = _db.Open();
            var reader = LedgerReadAccess.Require(_db, connection, _permissions, user, Modules.Customers);

            var payment = _db.QuerySingle<PaymentRow>(connection, @"
SELECT p.id AS id, p.date AS date, p.method AS method, p.amount_paisa AS amountPaisa,
       p.ref AS ref, p.customer_id AS customerId, p.note AS note, c.name AS customerName, c.phone AS customerPhone,
       IFNULL(c.opening_balance_paisa, 0) AS openingPaisa, c.balance_paisa AS balancePaisa
FROM payments p
JOIN customers c ON c.id = p.customer_id
WHERE p.id = @id AND p.sale_id IS NULL AND p.purchase_id IS NULL
  AND p.provisional_return_id IS NULL;", new { id = paymentId });

            if (payment is null || payment.CustomerId <= 0)
            {
                return ServiceResult<ReceiptDocument>.Fail(
                    "That receipt was not found. Only money received on the khata has a PAY- receipt.");
            }

            var paymentIsAdvance = CustomerAdvancePolicy.IsAdvanceReference(payment.Ref);
            PaymentRow? linkedAdvance = null;
            if (!paymentIsAdvance)
            {
                linkedAdvance = _db.QuerySingle<PaymentRow>(connection, @"
SELECT p.id AS id, p.date AS date, p.method AS method, p.amount_paisa AS amountPaisa,
       p.ref AS ref, p.customer_id AS customerId, p.note AS note
FROM payments p
WHERE p.customer_id = @customerId AND p.ref = @ref AND p.sale_id IS NULL
  AND p.purchase_id IS NULL AND p.provisional_return_id IS NULL AND p.amount_paisa > 0;",
                    new
                    {
                        customerId = payment.CustomerId,
                        @ref = CustomerAdvancePolicy.CollectionRefPrefix + payment.Id.ToString(CultureInfo.InvariantCulture)
                    });
            }

            var code = paymentIsAdvance
                ? "ADV-PAY-" + payment.Id.ToString("D4", CultureInfo.InvariantCulture)
                : "PAY-" + payment.Id.ToString("D4", CultureInfo.InvariantCulture);
            var balanceCode = linkedAdvance is null ? code
                : "ADV-PAY-" + linkedAdvance.Id.ToString("D4", CultureInfo.InvariantCulture);
            var balanceAfter = BalanceAt(connection, payment.CustomerId, payment.OpeningPaisa, balanceCode)
                               ?? payment.BalancePaisa;
            var advancePaisa = paymentIsAdvance ? payment.AmountPaisa : linkedAdvance?.AmountPaisa ?? 0;
            var returnedPaisa = CustomerAdvancePolicy.ReturnedPaisaFromNote(payment.Note);
            var keptPaisa = checked(payment.AmountPaisa + (paymentIsAdvance ? 0 : advancePaisa));
            var receivedPaisa = checked(keptPaisa + returnedPaisa);
            // Advance is tracked separately; only the ordinary collection row moves khata debt.
            var balanceBefore = balanceAfter + (paymentIsAdvance ? 0 : payment.AmountPaisa);

            var width = _settings.GetInt("printer.width", 58) >= 80 ? 48 : 32;
            var document = new ReceiptDocument
            {
                Title = (paymentIsAdvance ? "Advance " : "Receipt ") + code,
                Width = width,
                AutoCut = _settings.GetBool("printer.autoCut", true),
                Copies = Math.Clamp(_settings.GetInt("printer.copies", 1), 1, 3)
            };

            void Add(string text, ReceiptAlign align = ReceiptAlign.Left, bool bold = false, bool big = false) =>
                document.Lines.Add(new ReceiptLine(ReceiptService.Fit(text, width), align, bold, big));

            void Pair(string left, string right, bool bold = false) =>
                document.Lines.Add(new ReceiptLine(ReceiptService.TwoColumns(left, right, width), ReceiptAlign.Left, bold));

            var shop = _settings.GetString("store.name");
            Add(string.IsNullOrWhiteSpace(shop) ? "Area11" : shop, ReceiptAlign.Center, bold: true);
            Add(paymentIsAdvance ? "CUSTOMER ADVANCE" : "MONEY RECEIVED", ReceiptAlign.Center, bold: true, big: true);
            document.Lines.Add(ReceiptLine.Sep(width));

            Pair("Receipt", code, bold: true);
            Pair("Date", (payment.Date ?? string.Empty).Length >= 16
                ? payment.Date![..16]
                : payment.Date ?? string.Empty);

            Add(payment.CustomerName, bold: true);

            if (!string.IsNullOrWhiteSpace(payment.CustomerPhone))
            {
                Add(payment.CustomerPhone!);
            }

            document.Lines.Add(ReceiptLine.Sep(width));
            Pair("Udhaar before", Money.Fixed(balanceBefore));
            if (paymentIsAdvance)
            {
                if (returnedPaisa > 0) Pair("Received now", Money.Fixed(receivedPaisa), bold: true);
                Pair("Advance kept", Money.Fixed(payment.AmountPaisa), bold: true);
            }
            else
            {
                Pair("Received now", Money.Fixed(receivedPaisa), bold: true);
                if (linkedAdvance is null && returnedPaisa > 0)
                    Pair("Khata applied", Money.Fixed(payment.AmountPaisa));
                if (linkedAdvance is not null)
                {
                    Pair("Khata paid", Money.Fixed(payment.AmountPaisa));
                    Pair("Advance added", Money.Fixed(advancePaisa));
                }
            }
            if (returnedPaisa > 0) Add("returned " + Money.Format(returnedPaisa), bold: true);
            Pair("Udhaar after", Money.Fixed(balanceAfter), bold: true);

            var displayNote = CustomerAdvancePolicy.WithoutReturnedMarker(payment.Note);
            if (!string.IsNullOrWhiteSpace(displayNote))
            {
                document.Lines.Add(ReceiptLine.Sep(width));
                Add("Note: " + displayNote.Trim());
            }

            document.Lines.Add(ReceiptLine.Sep(width));
            Add("Received by: " + reader.Name);
            Add("Signature: ______________");
            document.Lines.Add(ReceiptLine.Sep(width));

            var footer = _settings.GetString("store.footerNote");
            if (!string.IsNullOrWhiteSpace(footer))
            {
                Add(footer, ReceiptAlign.Center);
            }

            return ServiceResult<ReceiptDocument>.Success(document);
        }
        catch (ValidationException exception)
        {
            return ServiceResult<ReceiptDocument>.Fail(exception.Message);
        }
        catch (Exception exception)
        {
            _log.Error("The receipt for payment " + paymentId + " could not be prepared.", exception);
            return ServiceResult<ReceiptDocument>.Fail("The receipt could not be prepared. Refresh and try again.");
        }
    }

    /// <summary>The balance right after a movement with this code, replayed from the ledger.</summary>
    private long? BalanceAt(SqliteConnection connection, int customerId, long openingPaisa, string code)
    {
        var running = openingPaisa;

        foreach (var movement in ReadMovements(connection, customerId))
        {
            running += movement.DebitPaisa;
            running -= movement.CreditPaisa;

            if (running < 0 && movement.Kind == "return")
            {
                running = 0;
            }

            if (string.Equals(movement.Code, code, StringComparison.Ordinal))
            {
                return running;
            }
        }

        return null;
    }

    /// <summary>`2026-10` or null; anything else is refused rather than guessed.</summary>
    private static string? NormalizeMonth(string? month)
    {
        var clean = (month ?? string.Empty).Trim();

        if (clean.Length == 0)
        {
            return null;
        }

        if (clean.Length != 7 || clean[4] != '-')
        {
            return null;
        }

        if (!int.TryParse(clean[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            || !int.TryParse(clean[5..], NumberStyles.None, CultureInfo.InvariantCulture, out var monthNumber))
        {
            return null;
        }

        return year is < 2000 or > 2100 || monthNumber is < 1 or > 12 ? null : clean;
    }

    // ------------------------------------------------------------------ loyalty

    /// <summary>
    /// Stars 1-5 from points: the fifth step is reached exactly at `loyalty.vipThreshold`, so the
    /// number in Settings is the only place the owner has to change.
    /// </summary>
    public static int StarsFor(int points, int vipThreshold = 500) =>
        Loyalty.StarsFor(points, vipThreshold);

    /// <summary>
    /// Points earned by a bill. Integer paisa divided by the rupee value of one point, so no money
    /// rounding is involved and nothing can drift.
    /// </summary>
    public static int PointsFor(long totalPaisa, int rupeesPerPoint = 100)
    {
        var perPoint = Math.Max(1, rupeesPerPoint) * 100L;

        return (int)Math.Min(int.MaxValue, Math.Max(0, totalPaisa) / perPoint);
    }

    /// <summary>
    /// Hands the earned points to the customer and raises the stars; the fifth star makes a Normal
    /// customer VIP. Called inside the sale's own transaction, so a rolled-back bill grants nothing.
    /// </summary>
    internal static void AwardPoints(
        Database db, SqliteConnection connection, SettingsService settings, User? user,
        int customerId, int points, AuditService? audit)
    {
        if (points <= 0)
        {
            return;
        }

        db.Execute(connection,
            "UPDATE customers SET loyalty_points = MAX(0, loyalty_points + @points) WHERE id = @id;",
            new { points, id = customerId });

        PromoteStars(db, connection, settings, user, customerId, audit);
    }

    /// <summary>Takes points back when money is returned, so a refund cannot buy free points.</summary>
    internal static void ReversePoints(
        Database db, SqliteConnection connection, SettingsService settings,
        int customerId, long refundPaisa, int rupeesPerPoint)
    {
        var points = PointsFor(refundPaisa, rupeesPerPoint);

        if (points <= 0)
        {
            return;
        }

        db.Execute(connection,
            "UPDATE customers SET loyalty_points = MAX(0, loyalty_points - @points) WHERE id = @id;",
            new { points, id = customerId });

        PromoteStars(db, connection, settings, null, customerId, null);
    }

    private static void PromoteStars(
        Database db, SqliteConnection connection, SettingsService settings, User? user,
        int customerId, AuditService? audit)
    {
        var row = db.QuerySingle<PointsRow>(connection, @"
SELECT loyalty_points AS points, category AS category, IFNULL(stars, 1) AS stars
FROM customers WHERE id = @id;", new { id = customerId });

        if (row is null)
        {
            return;
        }

        var stars = StarsFor(row.Points, settings.GetInt("loyalty.vipThreshold", 500));

        if (stars > row.Stars)
        {
            db.Execute(connection, "UPDATE customers SET stars = @stars WHERE id = @id;",
                new { stars, id = customerId });
        }

        var loyaltyOn = settings.GetBool("loyalty.enabled", false);

        // Only an upgrade, and only from Normal: a VIP the owner set by hand is never demoted.
        if (loyaltyOn && stars >= MaxStars && !string.Equals(row.Category, "vip", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(row.Category, "doctor", StringComparison.OrdinalIgnoreCase))
        {
            db.Execute(connection, "UPDATE customers SET category = 'vip' WHERE id = @id;", new { id = customerId });

            audit?.Record(connection, user, "Customers", "vip_promoted", "customers", customerId.ToString(),
                oldValue: row.Category, newValue: "vip");
        }
    }

    // -------------------------------------------------------------------- reads

    private List<LedgerLine> ReadMovements(SqliteConnection connection, int customerId)
    {
        // Three sources, one order. A credit bill adds to the khata; a collection and a return's
        // credit part take money off it. Cash bills are listed for the history but move nothing.
        var output = new List<LedgerLine>();

        // The aliases are the property names: Dapper matches a column to a property by name (case
        // and underscores ignored), so "debit" would never reach DebitPaisa and the page would
        // quietly show a balance of zero.
        var bills = _db.Query<MovementRow>(connection, @"
SELECT s.id AS id, s.date AS date,
       CASE WHEN s.due_paisa > 0 THEN 'bill' ELSE 'cash_bill' END AS kind,
       s.code AS code, s.due_paisa AS debitPaisa, 0 AS creditPaisa,
       s.total_paisa AS totalPaisa
FROM sales s
WHERE s.customer_id = @id AND s.status IN ('paid', 'partial', 'credit')
ORDER BY s.date, s.id;", new { id = customerId });

        foreach (var bill in bills)
        {
            output.Add(new LedgerLine
            {
                Id = bill.Id,
                Date = bill.Date ?? string.Empty,
                Kind = bill.Kind,
                Code = bill.Code,
                Description = bill.DebitPaisa > 0
                    ? "Bill " + Money.Format(bill.TotalPaisa) + ", udhaar " + Money.Format(bill.DebitPaisa)
                    : "Bill " + Money.Format(bill.TotalPaisa) + " paid",
                DebitPaisa = bill.DebitPaisa
            });
        }

        var payments = _db.Query<MovementRow>(connection, @"
SELECT p.id AS id, p.date AS date,
       CASE WHEN p.ref LIKE @advancePrefix || '%' THEN 'advance' ELSE 'collection' END AS kind,
       CASE WHEN p.ref LIKE @advancePrefix || '%'
            THEN 'ADV-PAY-' || printf('%04d', p.id)
            ELSE 'PAY-' || printf('%04d', p.id) END AS code,
       0 AS debitPaisa,
       CASE WHEN p.ref LIKE @advancePrefix || '%' THEN 0 ELSE p.amount_paisa END AS creditPaisa,
       CASE WHEN p.ref LIKE @advancePrefix || '%' THEN p.amount_paisa ELSE 0 END AS advancePaisa,
       p.note AS note, p.method AS method
FROM payments p
WHERE p.customer_id = @id AND p.sale_id IS NULL AND p.purchase_id IS NULL
  AND p.provisional_return_id IS NULL
ORDER BY p.date, p.id;", new { id = customerId, advancePrefix = CustomerAdvancePolicy.PaymentRefPrefix });

        foreach (var payment in payments)
        {
            var isAdvance = payment.Kind == "advance";
            output.Add(new LedgerLine
            {
                Id = payment.Id,
                Date = payment.Date ?? string.Empty,
                Kind = payment.Kind,
                Code = payment.Code,
                Description = isAdvance
                    ? payment.Note ?? "Customer advance kept"
                    : "Money received (" + (payment.Method ?? "cash") + ")",
                CreditPaisa = payment.CreditPaisa,
                AdvancePaisa = payment.AdvancePaisa
            });
        }

        var returns = _db.Query<MovementRow>(connection, @"
SELECT r.id AS id, r.date AS date, 'return' AS kind, r.code AS code, 0 AS debitPaisa, r.credit_reduced_paisa AS creditPaisa,
       r.refund_paisa AS totalPaisa, r.qcode AS qcode
FROM sale_returns r
JOIN sales s ON s.id = r.sale_id
WHERE s.customer_id = @id AND r.credit_reduced_paisa > 0
ORDER BY r.date, r.id;", new { id = customerId });

        foreach (var ret in returns)
        {
            output.Add(new LedgerLine
            {
                Id = ret.Id,
                Date = ret.Date ?? string.Empty,
                Kind = "return",
                Code = ret.Code,
                Description = "Return " + Money.Format(ret.TotalPaisa) + ", khata reduced",
                CreditPaisa = ret.CreditPaisa
            });
        }

        // Oldest first; a stable order matters because the running balance is rebuilt line by line.
        return output
            .OrderBy(line => line.Date, StringComparer.Ordinal)
            .ThenBy(line => line.Kind is "bill" or "cash_bill" ? 0
                : line.Kind is "collection" or "advance" ? 1
                : 2)
            .ThenBy(line => line.Id)
            .ToList();
    }

    // -------------------------------------------------------------------- types

    private sealed class BalanceRow
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public long BalancePaisa { get; set; }
    }

    private sealed class PaymentRow
    {
        public int Id { get; set; }

        public string? Date { get; set; }

        public string? Method { get; set; }

        public long AmountPaisa { get; set; }

        public string? Ref { get; set; }

        public int CustomerId { get; set; }

        public string? Note { get; set; }

        public string CustomerName { get; set; } = string.Empty;

        public string? CustomerPhone { get; set; }

        public long OpeningPaisa { get; set; }

        public long BalancePaisa { get; set; }
    }

    private sealed class PointsRow
    {
        public int Points { get; set; }

        public string? Category { get; set; }

        public int Stars { get; set; } = 1;
    }

    private sealed class MovementRow
    {
        public int Id { get; set; }

        public string? Date { get; set; }

        public string Kind { get; set; } = "bill";

        public string Code { get; set; } = string.Empty;

        public long DebitPaisa { get; set; }

        public long CreditPaisa { get; set; }

        public long AdvancePaisa { get; set; }

        public long TotalPaisa { get; set; }

        public string? Note { get; set; }

        public string? Method { get; set; }

        public string? QCode { get; set; }
    }
}
