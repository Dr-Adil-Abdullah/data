using Area11.Core.Models;
using Area11.Core.Services;
using Xunit;

namespace Area11.Tests;

/// <summary>Pure synthetic checks for standalone account splits. No database is opened.</summary>
public sealed class AccountPaymentPlanValidatorTests
{
    private const long Balance = 1_000_000;

    private static PaymentPart Part(string route, long amount, string? wallet = null) => new()
    {
        Route = route,
        AmountPaisa = amount,
        WalletId = wallet
    };

    private static AccountPaymentPlanResult Plan(
        long total, long balance, params PaymentPart[] parts) =>
        AccountPaymentPlanValidator.Validate(new PaymentPlan
        {
            Route = PaymentRoutes.Split,
            TotalPaisa = total,
            Parts = parts.ToList()
        }, balance);

    private static void HasError(AccountPaymentPlanResult result, string text) =>
        Assert.Contains(result.Errors, error => error.Contains(text, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void PlannerUsesOnlyTheUnpaidRemainderAsCreditWithoutMutatingInput()
    {
        var supplied = new[]
        {
            Part(PaymentRoutes.Cash, 500_000),
            Part(PaymentRoutes.Online, 200_000, "bank")
        };
        var result = Plan(Balance, Balance, supplied);

        Assert.True(result.IsValid, string.Join(" | ", result.Errors));
        Assert.True(result.CanPost);
        Assert.Equal(700_000, result.PaidPaisa);
        Assert.Equal(300_000, result.CreditPaisa);
        Assert.Equal(Balance, result.PartsTotalPaisa);
        Assert.Equal(0, result.RemainingPaisa);
        Assert.Equal(3, result.Parts.Count);
        Assert.Equal(PaymentRoutes.Credit, result.Parts[^1].Route);
        Assert.Equal(300_000, result.Parts[^1].AmountPaisa);
        Assert.Equal(2, supplied.Length);
    }

    [Fact]
    public void PlannerRefusesAnEnteredCreditThatIsNotTheRemainder()
    {
        var result = Plan(Balance, Balance,
            Part(PaymentRoutes.Cash, 500_000),
            Part(PaymentRoutes.Online, 200_000, "bank"),
            Part(PaymentRoutes.Credit, 250_000));

        Assert.False(result.IsValid);
        HasError(result, "Credit must equal");
    }

    [Fact]
    public void PlannerRefusesCreditOnlyAndDoesNotInventCash()
    {
        var result = Plan(Balance, Balance, Part(PaymentRoutes.Credit, Balance));

        Assert.False(result.IsValid);
        Assert.Equal(0, result.PaidPaisa);
        HasError(result, "Credit-only");
    }

    [Fact]
    public void PlannerUsesZeroCreditOnTheExactAdvancePath()
    {
        var result = Plan(1_200_000, Balance, Part(PaymentRoutes.Cash, 1_200_000));

        Assert.True(result.IsValid, string.Join(" | ", result.Errors));
        Assert.True(result.CanPost);
        Assert.Equal(1_200_000, result.PaidPaisa);
        Assert.Equal(0, result.CreditPaisa);
        Assert.Equal(1_200_000, result.PartsTotalPaisa);
    }

    [Fact]
    public void PlannerDistinguishesBalanceAdvanceFromOverSplit()
    {
        var advance = Plan(Balance, Balance, Part(PaymentRoutes.Cash, 1_200_000));
        Assert.True(advance.IsValid, string.Join(" | ", advance.Errors));
        Assert.True(advance.CanPost);
        Assert.Equal(1_200_000, advance.PaidPaisa);
        Assert.Equal(0, advance.CreditPaisa);
        Assert.Equal(1_200_000, advance.PartsTotalPaisa);
        Assert.Equal(0, advance.RemainingPaisa);

        var overSplit = Plan(Balance, 2 * Balance, Part(PaymentRoutes.Cash, 1_200_000));
        Assert.False(overSplit.IsValid);
        HasError(overSplit, "exceed the account split total");
    }

    [Fact]
    public void PlannerDoesNotCreateANewPayableThroughCredit()
    {
        var result = Plan(1_200_000, Balance, Part(PaymentRoutes.Cash, 700_000));

        Assert.False(result.IsValid);
        HasError(result, "above the current balance");
    }

    [Fact]
    public void AccountSplitAllowsOnlyOneWallet()
    {
        var different = Plan(500_000, 500_000,
            Part(PaymentRoutes.Online, 100_000, "easypaisa"),
            Part(PaymentRoutes.Online, 100_000, "jazzcash"));
        Assert.False(different.IsValid);
        HasError(different, "one Wallet");

        var same = Plan(500_000, 500_000,
            Part(PaymentRoutes.Online, 100_000, "easypaisa"),
            Part(PaymentRoutes.Online, 100_000, "EASYPAISA"));
        Assert.True(same.IsValid, string.Join(" | ", same.Errors));
        Assert.Equal(2, same.Parts.Count(part => part.Route == PaymentRoutes.Online));
    }

    [Fact]
    public void AccountSplitChecksTheSuppliedActiveWalletCatalog()
    {
        var result = AccountPaymentPlanValidator.Validate(new PaymentPlan
        {
            Route = PaymentRoutes.Split,
            TotalPaisa = 200_000,
            Parts = new List<PaymentPart> { Part(PaymentRoutes.Online, 200_000, "jazzcash") }
        }, 200_000, new[] { "easypaisa" });

        Assert.False(result.IsValid);
        HasError(result, "not in the supplied active wallet list");
    }

    [Fact]
    public void AccountSplitOverflowIsRejectedInsteadOfWrapping()
    {
        var result = Plan(long.MaxValue, long.MaxValue,
            Part(PaymentRoutes.Cash, long.MaxValue), Part(PaymentRoutes.Cash, 1));

        Assert.False(result.IsValid);
        HasError(result, "too large");
    }

    [Theory]
    [InlineData("card")]
    [InlineData("goods")]
    [InlineData("split")]
    public void UnknownGoodsAndNestedRoutesAreRejected(string route)
    {
        var result = Plan(200_000, 200_000,
            Part(route, 100_000), Part(PaymentRoutes.Cash, 100_000));

        Assert.False(result.IsValid);
        Assert.DoesNotContain(result.Parts, part => part.Route == PaymentRoutes.Cash && part.AmountPaisa == 200_000);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void AccountSplitPartsMustBePositive(long amount)
    {
        var result = Plan(100_000, 100_000, Part(PaymentRoutes.Cash, amount));

        Assert.False(result.IsValid);
        HasError(result, "positive amount");
    }

    [Theory]
    [InlineData("cash")]
    [InlineData("online")]
    [InlineData("credit")]
    public void StandaloneAccountPlannerDoesNotReplaceDirectRouteValidation(string route)
    {
        var result = AccountPaymentPlanValidator.Validate(new PaymentPlan
        {
            Route = route,
            TotalPaisa = 100_000
        }, 100_000);

        Assert.False(result.IsValid);
        HasError(result, "Choose split");
    }
}
