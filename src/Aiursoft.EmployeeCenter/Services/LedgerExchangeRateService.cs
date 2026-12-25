using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services;

/// <summary>
/// Ledger adapter for the controlled global exchange-rate master.
/// </summary>
public class LedgerExchangeRateService(
    EmployeeCenterDbContext dbContext,
    Currencies.ExchangeRateService exchangeRateService)
{
    /// <summary>
    /// Returns how many base-currency units equal one account-currency unit.
    /// A missing conversion blocks the dashboard rather than silently inventing a rate.
    /// </summary>
    public async Task<Dictionary<string, decimal>> GetLatestExchangeRatesAsync(
        int entityId,
        string baseCurrency,
        DateTime? businessDate = null)
    {
        var normalizedBase = Currencies.CurrencyService.NormalizeCode(baseCurrency);
        var rates = new Dictionary<string, decimal> { [normalizedBase] = 1m };
        var currencies = await dbContext.FinanceAccounts.AsNoTracking()
            .Where(account => account.CompanyEntityId == entityId && !account.IsArchived)
            .Select(account => account.Currency)
            .Distinct()
            .ToListAsync();

        foreach (var currency in currencies.Where(currency => currency != normalizedBase))
        {
            rates[currency] = (await exchangeRateService.GetRateAsync(
                currency, normalizedBase, businessDate ?? DateTime.UtcNow)).Rate;
        }

        return rates;
    }

    public Task<Currencies.ExchangeRateQuote> GetRateAsync(
        string sourceCurrency,
        string destinationCurrency,
        DateTime transactionTime,
        CancellationToken cancellationToken = default) =>
        exchangeRateService.GetRateAsync(sourceCurrency, destinationCurrency, transactionTime, cancellationToken);
}
