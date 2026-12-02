namespace SplitMate.Domain.Money;

public readonly record struct ShareSnapshot(Guid UserId, decimal Paid, decimal Owed);

public sealed record ExpenseSnapshot(Guid? GroupId, string Currency, IReadOnlyList<ShareSnapshot> Shares);

/// <summary><see cref="From"/> owes <see cref="To"/> <see cref="Amount"/> (always positive).</summary>
public sealed record Debt(Guid? GroupId, string Currency, Guid From, Guid To, decimal Amount);

/// <summary>
/// Computes who owes whom. Inside a group with "simplify debts" on, balances are reduced to the
/// fewest payments; otherwise (and outside groups) debts stay between the people who shared costs.
/// </summary>
public static class BalanceEngine
{
    private const decimal Epsilon = 0.005m;

    public static List<Debt> ComputeDebts(
        IEnumerable<ExpenseSnapshot> expenses,
        IReadOnlyDictionary<Guid, bool> simplifyByGroup)
    {
        var result = new List<Debt>();

        foreach (var bucket in expenses.GroupBy(e => (e.GroupId, e.Currency)))
        {
            var (groupId, currency) = bucket.Key;
            var simplify = groupId is { } g && simplifyByGroup.TryGetValue(g, out var s) && s;

            if (simplify)
            {
                var nets = NetBalances(bucket);
                result.AddRange(Simplify(nets).Select(t => new Debt(groupId, currency, t.From, t.To, t.Amount)));
            }
            else
            {
                var pair = new Dictionary<(Guid, Guid), decimal>();
                foreach (var expense in bucket)
                {
                    foreach (var (from, to, amount) in PairwiseForExpense(expense.Shares))
                    {
                        // Keep a single signed entry per unordered pair: key (low, high), positive = low owes high.
                        var (key, sign) = from.CompareTo(to) < 0 ? ((from, to), 1m) : ((to, from), -1m);
                        pair[key] = pair.GetValueOrDefault(key) + sign * amount;
                    }
                }

                foreach (var ((low, high), value) in pair)
                {
                    var rounded = Math.Round(value, 2);
                    if (Math.Abs(rounded) < 0.01m) continue;
                    result.Add(rounded > 0
                        ? new Debt(groupId, currency, low, high, rounded)
                        : new Debt(groupId, currency, high, low, -rounded));
                }
            }
        }

        return result;
    }

    /// <summary>Net position per user (positive = is owed money).</summary>
    public static Dictionary<Guid, decimal> NetBalances(IEnumerable<ExpenseSnapshot> expenses)
    {
        var nets = new Dictionary<Guid, decimal>();
        foreach (var share in expenses.SelectMany(e => e.Shares))
            nets[share.UserId] = nets.GetValueOrDefault(share.UserId) + share.Paid - share.Owed;
        return nets;
    }

    /// <summary>
    /// Debts created by one expense. Each debtor's shortfall is allocated across the payers in
    /// proportion to how much each payer is owed, which handles multiple payers correctly.
    /// </summary>
    public static IEnumerable<(Guid From, Guid To, decimal Amount)> PairwiseForExpense(IReadOnlyList<ShareSnapshot> shares)
    {
        var nets = shares
            .GroupBy(s => s.UserId)
            .Select(g => (UserId: g.Key, Net: g.Sum(x => x.Paid - x.Owed)))
            .ToList();

        var creditors = nets.Where(n => n.Net > Epsilon).ToList();
        var debtors = nets.Where(n => n.Net < -Epsilon).ToList();
        var totalCredit = creditors.Sum(c => c.Net);
        if (totalCredit <= 0) yield break;

        foreach (var debtor in debtors)
        foreach (var creditor in creditors)
            yield return (debtor.UserId, creditor.UserId, -debtor.Net * creditor.Net / totalCredit);
    }

    /// <summary>Greedy minimum-transfers settlement of net balances.</summary>
    public static List<(Guid From, Guid To, decimal Amount)> Simplify(IReadOnlyDictionary<Guid, decimal> nets)
    {
        var creditors = nets.Where(n => n.Value > Epsilon)
            .Select(n => (Id: n.Key, Amount: Math.Round(n.Value, 2)))
            .OrderByDescending(n => n.Amount).ThenBy(n => n.Id).ToList();
        var debtors = nets.Where(n => n.Value < -Epsilon)
            .Select(n => (Id: n.Key, Amount: Math.Round(-n.Value, 2)))
            .OrderByDescending(n => n.Amount).ThenBy(n => n.Id).ToList();

        var transfers = new List<(Guid, Guid, decimal)>();
        int i = 0, j = 0;
        while (i < debtors.Count && j < creditors.Count)
        {
            var pay = Math.Min(debtors[i].Amount, creditors[j].Amount);
            if (pay >= 0.01m) transfers.Add((debtors[i].Id, creditors[j].Id, pay));

            debtors[i] = (debtors[i].Id, debtors[i].Amount - pay);
            creditors[j] = (creditors[j].Id, creditors[j].Amount - pay);
            if (debtors[i].Amount < 0.01m) i++;
            if (creditors[j].Amount < 0.01m) j++;
        }

        return transfers;
    }
}
