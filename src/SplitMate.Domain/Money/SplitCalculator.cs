namespace SplitMate.Domain.Money;

public sealed class SplitException(string message) : Exception(message);

public readonly record struct SplitInput(Guid UserId, decimal Value);

/// <summary>Turns a total and the user's split input into exact per-person owed amounts (2 decimals).</summary>
public static class SplitCalculator
{
    public static Dictionary<Guid, decimal> ComputeOwedShares(
        decimal amount, SplitType type, IReadOnlyList<SplitInput> splits)
    {
        if (amount <= 0) throw new SplitException("Amount must be greater than zero.");
        amount = Math.Round(amount, 2);

        if (splits.Count == 0) throw new SplitException("Select at least one person to split with.");
        if (splits.Select(s => s.UserId).Distinct().Count() != splits.Count)
            throw new SplitException("A person appears more than once in the split.");

        switch (type)
        {
            case SplitType.Equal:
                return Allocate(amount, splits.Select(s => (s.UserId, 1m)).ToList());

            case SplitType.Exact:
            {
                if (splits.Any(s => s.Value < 0)) throw new SplitException("Amounts cannot be negative.");
                var total = splits.Sum(s => Math.Round(s.Value, 2));
                if (total != amount)
                    throw new SplitException($"The amounts add up to {total:0.00}, not {amount:0.00}.");
                return splits.ToDictionary(s => s.UserId, s => Math.Round(s.Value, 2));
            }

            case SplitType.Percent:
            {
                if (splits.Any(s => s.Value < 0)) throw new SplitException("Percentages cannot be negative.");
                var total = splits.Sum(s => s.Value);
                if (Math.Abs(total - 100m) > 0.01m)
                    throw new SplitException($"The percentages add up to {total:0.##}%, not 100%.");
                return Allocate(amount, splits.Select(s => (s.UserId, s.Value)).ToList());
            }

            case SplitType.Shares:
            {
                if (splits.Any(s => s.Value < 0)) throw new SplitException("Shares cannot be negative.");
                if (splits.Sum(s => s.Value) <= 0) throw new SplitException("Enter at least one share.");
                return Allocate(amount, splits.Select(s => (s.UserId, s.Value)).ToList());
            }

            case SplitType.Adjustment:
            {
                var adjustments = splits.Sum(s => Math.Round(s.Value, 2));
                var remaining = amount - adjustments;
                if (remaining < 0)
                    throw new SplitException("Adjustments are larger than the total amount.");
                var equal = Allocate(remaining, splits.Select(s => (s.UserId, 1m)).ToList(), allowZero: true);
                var result = splits.ToDictionary(s => s.UserId, s => equal[s.UserId] + Math.Round(s.Value, 2));
                if (result.Values.Any(v => v < 0))
                    throw new SplitException("An adjustment makes someone's share negative.");
                return result;
            }

            default:
                throw new SplitException("Unknown split type.");
        }
    }

    /// <summary>Validates payers and returns their rounded paid amounts.</summary>
    public static Dictionary<Guid, decimal> ValidatePayers(decimal amount, IReadOnlyList<SplitInput> payers)
    {
        amount = Math.Round(amount, 2);
        if (payers.Count == 0) throw new SplitException("Choose who paid.");
        if (payers.Select(p => p.UserId).Distinct().Count() != payers.Count)
            throw new SplitException("A payer appears more than once.");
        if (payers.Any(p => p.Value < 0)) throw new SplitException("Paid amounts cannot be negative.");
        var total = payers.Sum(p => Math.Round(p.Value, 2));
        if (total != amount)
            throw new SplitException($"The payments add up to {total:0.00}, not {amount:0.00}.");
        return payers.Where(p => p.Value > 0).ToDictionary(p => p.UserId, p => Math.Round(p.Value, 2));
    }

    /// <summary>
    /// Splits <paramref name="amount"/> in proportion to weights using the largest-remainder
    /// method on whole cents, so results always add up to the amount exactly.
    /// </summary>
    public static Dictionary<Guid, decimal> Allocate(
        decimal amount, IReadOnlyList<(Guid UserId, decimal Weight)> weights, bool allowZero = false)
    {
        var totalWeight = weights.Sum(w => w.Weight);
        if (totalWeight <= 0)
        {
            if (allowZero) return weights.ToDictionary(w => w.UserId, _ => 0m);
            throw new SplitException("Nothing to split between.");
        }

        var cents = (long)Math.Round(amount * 100m);
        var raw = weights.Select(w => (w.UserId, Exact: cents * w.Weight / totalWeight)).ToList();
        var floors = raw.Select(r => (r.UserId, Cents: (long)Math.Floor(r.Exact), Remainder: r.Exact - Math.Floor(r.Exact))).ToList();
        var leftover = cents - floors.Sum(f => f.Cents);

        var order = floors
            .Select((f, index) => (f, index))
            .OrderByDescending(x => x.f.Remainder)
            .ThenBy(x => x.index)
            .Select(x => x.f.UserId)
            .Take((int)leftover)
            .ToHashSet();

        return floors.ToDictionary(
            f => f.UserId,
            f => (f.Cents + (order.Contains(f.UserId) ? 1 : 0)) / 100m);
    }
}
