using SplitMate.Domain;
using SplitMate.Domain.Money;

namespace SplitMate.UnitTests;

public class SplitCalculatorTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-00000000000c");

    [Fact]
    public void Equal_split_distributes_leftover_cents()
    {
        var owed = SplitCalculator.ComputeOwedShares(100m, SplitType.Equal, [new(A, 0), new(B, 0), new(C, 0)]);
        Assert.Equal(100m, owed.Values.Sum());
        Assert.Equal(33.34m, owed[A]);
        Assert.Equal(33.33m, owed[B]);
        Assert.Equal(33.33m, owed[C]);
    }

    [Fact]
    public void Exact_split_must_match_total()
    {
        Assert.Throws<SplitException>(() =>
            SplitCalculator.ComputeOwedShares(50m, SplitType.Exact, [new(A, 20), new(B, 20)]));
        var owed = SplitCalculator.ComputeOwedShares(50m, SplitType.Exact, [new(A, 20), new(B, 30)]);
        Assert.Equal(30m, owed[B]);
    }

    [Fact]
    public void Percent_split_requires_100_and_rounds_to_total()
    {
        Assert.Throws<SplitException>(() =>
            SplitCalculator.ComputeOwedShares(10m, SplitType.Percent, [new(A, 50), new(B, 40)]));
        var owed = SplitCalculator.ComputeOwedShares(10m, SplitType.Percent, [new(A, 33.33m), new(B, 33.33m), new(C, 33.34m)]);
        Assert.Equal(10m, owed.Values.Sum());
    }

    [Fact]
    public void Shares_split_is_proportional()
    {
        var owed = SplitCalculator.ComputeOwedShares(90m, SplitType.Shares, [new(A, 1), new(B, 2)]);
        Assert.Equal(30m, owed[A]);
        Assert.Equal(60m, owed[B]);
    }

    [Fact]
    public void Adjustment_split_adds_adjustments_on_top_of_equal_shares()
    {
        // 100 total, A has +20 extra: remaining 80 split two ways → A 60, B 40.
        var owed = SplitCalculator.ComputeOwedShares(100m, SplitType.Adjustment, [new(A, 20), new(B, 0)]);
        Assert.Equal(60m, owed[A]);
        Assert.Equal(40m, owed[B]);
    }

    [Fact]
    public void Payers_must_add_up()
    {
        Assert.Throws<SplitException>(() => SplitCalculator.ValidatePayers(100m, [new(A, 60), new(B, 30)]));
        var paid = SplitCalculator.ValidatePayers(100m, [new(A, 60), new(B, 40)]);
        Assert.Equal(2, paid.Count);
    }
}

public class BalanceEngineTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-00000000000c");
    private static readonly Guid G = Guid.NewGuid();

    private static ExpenseSnapshot Expense(Guid? group, params ShareSnapshot[] shares) => new(group, "USD", shares);

    [Fact]
    public void Simple_expense_creates_debts_to_payer()
    {
        // A pays 90 for A, B, C equally.
        var debts = BalanceEngine.ComputeDebts(
            [Expense(null, new(A, 90, 30), new(B, 0, 30), new(C, 0, 30))],
            new Dictionary<Guid, bool>());

        Assert.Equal(2, debts.Count);
        Assert.All(debts, d => Assert.Equal(A, d.To));
        Assert.All(debts, d => Assert.Equal(30m, d.Amount));
    }

    [Fact]
    public void Opposite_debts_between_two_people_net_out()
    {
        var debts = BalanceEngine.ComputeDebts(
        [
            Expense(null, new(A, 100, 50), new(B, 0, 50)), // B owes A 50
            Expense(null, new(B, 60, 30), new(A, 0, 30))   // A owes B 30
        ], new Dictionary<Guid, bool>());

        var debt = Assert.Single(debts);
        Assert.Equal(B, debt.From);
        Assert.Equal(A, debt.To);
        Assert.Equal(20m, debt.Amount);
    }

    [Fact]
    public void Simplify_debts_removes_chains()
    {
        // A owes B 10 and B owes C 10 → simplified: A owes C 10.
        var expenses = new[]
        {
            Expense(G, new(B, 10, 0), new(A, 0, 10)),
            Expense(G, new(C, 10, 0), new(B, 0, 10))
        };

        var simplified = BalanceEngine.ComputeDebts(expenses, new Dictionary<Guid, bool> { [G] = true });
        var debt = Assert.Single(simplified);
        Assert.Equal((A, C, 10m), (debt.From, debt.To, debt.Amount));

        var pairwise = BalanceEngine.ComputeDebts(expenses, new Dictionary<Guid, bool> { [G] = false });
        Assert.Equal(2, pairwise.Count);
    }

    [Fact]
    public void Multiple_payers_are_owed_proportionally()
    {
        // A paid 60, B paid 30, C paid 0; each owes 30. C owes A 30 (A is the only creditor).
        var debts = BalanceEngine.ComputeDebts(
            [Expense(null, new(A, 60, 30), new(B, 30, 30), new(C, 0, 30))],
            new Dictionary<Guid, bool>());

        var debt = Assert.Single(debts);
        Assert.Equal((C, A, 30m), (debt.From, debt.To, debt.Amount));
    }

    [Fact]
    public void Payment_settles_balance()
    {
        var debts = BalanceEngine.ComputeDebts(
        [
            Expense(null, new(A, 40, 20), new(B, 0, 20)), // B owes A 20
            Expense(null, new(B, 20, 0), new(A, 0, 20))   // B pays A 20
        ], new Dictionary<Guid, bool>());

        Assert.Empty(debts);
    }

    [Fact]
    public void Currencies_are_kept_separate()
    {
        var debts = BalanceEngine.ComputeDebts(
        [
            new ExpenseSnapshot(null, "USD", [new(A, 10, 5), new(B, 0, 5)]),
            new ExpenseSnapshot(null, "EUR", [new(B, 10, 5), new(A, 0, 5)])
        ], new Dictionary<Guid, bool>());

        Assert.Equal(2, debts.Count);
        Assert.Contains(debts, d => d.Currency == "USD" && d.From == B);
        Assert.Contains(debts, d => d.Currency == "EUR" && d.From == A);
    }
}
