using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

public static class ExpenseClaimAmountCalculator
{
    public static IReadOnlyList<(ExpenseItem Item, decimal Amount)> GetEffectiveApprovedItemAmounts(
        ExpenseClaim claim,
        int decimalPlaces = 4)
    {
        var items = claim.Items.Where(item => !item.IsDeleted)
            .OrderBy(item => item.Sequence)
            .ThenBy(item => item.Id)
            .ToList();
        var approvedTotal = claim.ApprovedTotal
            ?? throw new InvalidOperationException("The claim has no approved total.");
        if (items.Count == 0) throw new InvalidOperationException("The claim has no active expense items.");

        var recordedTotal = items.Sum(item => item.ApprovedAmount ?? item.ReimbursableAmount);
        if (recordedTotal == approvedTotal)
            return items.Select(item => (item, item.ApprovedAmount ?? item.ReimbursableAmount)).ToList();

        return AllocateAmount(items, item => item.ApprovedAmount ?? item.ReimbursableAmount, approvedTotal, decimalPlaces)
            .Select(value => (value.Value, value.Amount))
            .ToList();
    }

    public static IReadOnlyList<(T Value, decimal Amount)> AllocateAmount<T>(
        IReadOnlyList<T> values,
        Func<T, decimal> weightSelector,
        decimal total,
        int decimalPlaces = 4)
    {
        if (values.Count == 0) throw new InvalidOperationException("At least one allocation target is required.");
        if (total < 0) throw new InvalidOperationException("The allocated total cannot be negative.");
        if (decimalPlaces is < 0 or > 4) throw new ArgumentOutOfRangeException(nameof(decimalPlaces));
        if (decimal.Round(total, decimalPlaces) != total)
            throw new InvalidOperationException($"The allocated total allows at most {decimalPlaces} decimal places.");

        var weighted = values.Select((value, index) => new
        {
            Value = value,
            Index = index,
            Weight = weightSelector(value)
        }).ToList();
        if (weighted.Any(value => value.Weight < 0))
            throw new InvalidOperationException("Allocation weights cannot be negative.");
        var weightTotal = weighted.Sum(value => value.Weight);
        if (weightTotal <= 0)
            throw new InvalidOperationException("Allocation weights must total more than zero.");

        var factor = 1m;
        for (var index = 0; index < decimalPlaces; index++) factor *= 10m;
        var totalUnits = total * factor;
        var allocated = weighted.Select(value =>
        {
            var exactUnits = totalUnits * value.Weight / weightTotal;
            var units = decimal.Floor(exactUnits);
            return new
            {
                value.Value,
                value.Index,
                Units = units,
                Remainder = exactUnits - units
            };
        }).ToList();
        var remainingUnits = checked((int)(totalUnits - allocated.Sum(value => value.Units)));
        var recipients = allocated.OrderByDescending(value => value.Remainder)
            .ThenBy(value => value.Index)
            .Take(remainingUnits)
            .Select(value => value.Index)
            .ToHashSet();

        return allocated.OrderBy(value => value.Index)
            .Select(value => (value.Value, (value.Units + (recipients.Contains(value.Index) ? 1m : 0m)) / factor))
            .ToList();
    }
}
