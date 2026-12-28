using System.Globalization;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services;

/// <summary>
/// Service for looking up the latest exchange rates between currencies
/// based on historical transaction data, with optional explicit FX overrides.
/// </summary>
public class LedgerExchangeRateService(EmployeeCenterDbContext dbContext)
{
    /// <summary>
    /// Gets the latest exchange rates for all currencies used by active accounts of an entity,
    /// relative to the specified base currency.
    /// Rates are derived from the most recent transaction between each currency pair.
    /// </summary>
    /// <param name="entityId">The company entity ID.</param>
    /// <param name="baseCurrency">The base currency to convert to (e.g. "CNY").</param>
    /// <returns>
    /// A dictionary where key = currency code, value = how many units of base currency per 1 unit of that currency.
    /// The base currency itself always has rate = 1.
    /// </returns>
    public async Task<Dictionary<string, decimal>> GetLatestExchangeRatesAsync(int entityId, string baseCurrency)
    {
        var rates = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { [baseCurrency] = 1 };
        var accounts = await dbContext.FinanceAccounts
            .Where(a => a.CompanyEntityId == entityId)
            .ToListAsync();

        var currencies = accounts.Select(a => a.Currency).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(c => !string.Equals(c, baseCurrency, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var currency in currencies)
        {
            var rate = await dbContext.Transactions
                .Where(t => t.SourceAccount!.CompanyEntityId == entityId &&
                            ((t.SourceAccount!.Currency == currency && t.DestinationAccount!.Currency == baseCurrency) ||
                             (t.SourceAccount!.Currency == baseCurrency && t.DestinationAccount!.Currency == currency)))
                .OrderByDescending(t => t.TransactionTime)
                .Select(t => t.SourceAccount!.Currency == currency ? t.ExchangeRate : 1 / t.ExchangeRate)
                .FirstOrDefaultAsync();
            rates[currency] = rate == 0 ? 1 : rate;
        }

        return rates;
    }

    /// <summary>
    /// Gets exchange rates for an entity, applying any explicit caller-provided FX overrides
    /// (e.g. period-end official closing rates for audit reports).
    /// </summary>
    public async Task<Dictionary<string, decimal>> GetEffectiveExchangeRatesAsync(
        int entityId,
        string baseCurrency,
        IReadOnlyDictionary<string, decimal>? overrides = null)
    {
        var rates = await GetLatestExchangeRatesAsync(entityId, baseCurrency);
        if (overrides != null)
        {
            foreach (var kv in overrides)
            {
                if (!string.Equals(kv.Key, baseCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    rates[kv.Key.ToUpperInvariant()] = kv.Value;
                }
            }
        }

        return rates;
    }

    /// <summary>
    /// Parses a comma-separated FX override string like "USD=7.78,PLN=1.95".
    /// Returns an error message if malformed; otherwise returns the parsed dictionary.
    /// </summary>
    public static (Dictionary<string, decimal>? Overrides, string? Error) ParseFxOverrides(string? fx)
    {
        if (string.IsNullOrWhiteSpace(fx))
        {
            return (null, null);
        }

        var result = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var parts = fx.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            var eqIndex = part.IndexOf('=');
            if (eqIndex <= 0 || eqIndex == part.Length - 1)
            {
                return (null, $"Invalid fx override '{part}'. Expected format: CURRENCY=RATE (e.g. USD=7.78,PLN=1.95).");
            }

            var currency = part[..eqIndex].Trim().ToUpperInvariant();
            var rawRate = part[(eqIndex + 1)..].Trim();
            if (currency.Length is < 2 or > 10 || !currency.All(char.IsLetter))
            {
                return (null, $"Invalid currency code '{currency}' in fx override '{part}'.");
            }

            if (!decimal.TryParse(rawRate, NumberStyles.Number, CultureInfo.InvariantCulture, out var rate) || rate <= 0)
            {
                return (null, $"Invalid exchange rate '{rawRate}' for currency '{currency}'. Rate must be a positive number.");
            }

            result[currency] = rate;
        }

        return (result, null);
    }
}
