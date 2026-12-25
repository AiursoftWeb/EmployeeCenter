namespace Aiursoft.EmployeeCenter.Services;

/// <summary>
/// Exact converter for legacy collection tables whose amounts are fixed cents regardless of currency metadata.
/// </summary>
public static class LegacyMoney
{
    public static long ToMinorUnits(decimal amount, string fieldName)
    {
        if (decimal.Round(amount, 2) != amount)
            throw new InvalidOperationException($"{fieldName} allows exactly two decimal places for legacy fixed-cent compatibility.");
        try
        {
            var scaled = checked(amount * 100m);
            if (decimal.Truncate(scaled) != scaled)
                throw new InvalidOperationException($"{fieldName} cannot be represented as exact legacy cents.");
            return checked((long)scaled);
        }
        catch (OverflowException)
        {
            throw new InvalidOperationException($"{fieldName} is outside the legacy fixed-cent range.");
        }
    }

    public static decimal FromMinorUnits(long amount) => amount / 100m;
}
