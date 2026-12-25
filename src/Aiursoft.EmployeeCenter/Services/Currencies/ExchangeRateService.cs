using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Currencies;

public sealed record ExchangeRateQuote(
    string FromCurrencyCode,
    string ToCurrencyCode,
    decimal Rate,
    DateTime BusinessDate,
    Guid? DefinitionId,
    bool IsReciprocal,
    DateTime? EffectiveFrom)
{
    public string Explanation => FromCurrencyCode == ToCurrencyCode
        ? "Same currency: rate is always 1."
        : IsReciprocal
            ? $"Reciprocal fallback from configured {ToCurrencyCode} → {FromCurrencyCode} rate."
            : "Direct configured rate.";
}

public class ExchangeRateService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public async Task<ExchangeRateQuote> GetRateAsync(
        string fromCurrencyCode,
        string toCurrencyCode,
        DateTime businessDate,
        CancellationToken cancellationToken = default)
    {
        var from = CurrencyService.NormalizeCode(fromCurrencyCode);
        var to = CurrencyService.NormalizeCode(toCurrencyCode);
        var applicableBefore = businessDate.Date.AddDays(1);
        if (from == to) return new ExchangeRateQuote(from, to, 1m, businessDate, null, false, null);

        var direct = await dbContext.ExchangeRateDefinitions.AsNoTracking()
            .Where(rate => rate.IsActive && rate.FromCurrencyCode == from && rate.ToCurrencyCode == to &&
                           rate.EffectiveFrom < applicableBefore)
            .OrderByDescending(rate => rate.EffectiveFrom)
            .ThenByDescending(rate => rate.CreationTime)
            .FirstOrDefaultAsync(cancellationToken);
        if (direct != null)
        {
            if (direct.Rate <= 0)
                throw InvalidStoredRate(direct, "the configured direct rate is not positive");
            return new ExchangeRateQuote(from, to, direct.Rate, businessDate, direct.Id, false, direct.EffectiveFrom);
        }

        var reverse = await dbContext.ExchangeRateDefinitions.AsNoTracking()
            .Where(rate => rate.IsActive && rate.FromCurrencyCode == to && rate.ToCurrencyCode == from &&
                           rate.EffectiveFrom < applicableBefore)
            .OrderByDescending(rate => rate.EffectiveFrom)
            .ThenByDescending(rate => rate.CreationTime)
            .FirstOrDefaultAsync(cancellationToken);
        if (reverse != null)
        {
            if (reverse.Rate <= 0)
                throw InvalidStoredRate(reverse, "the configured reverse rate is not positive");
            var reciprocal = decimal.Round(1m / reverse.Rate, 8, MidpointRounding.AwayFromZero);
            if (reciprocal <= 0)
                throw InvalidStoredRate(reverse, "its reciprocal rounds to zero at 8 decimal places");
            return new ExchangeRateQuote(
                from,
                to,
                reciprocal,
                businessDate,
                reverse.Id,
                true,
                reverse.EffectiveFrom);
        }

        throw new InvalidOperationException(
            $"No exchange rate is configured for {from} → {to} on {businessDate:yyyy-MM-dd}. Add a direct or reverse rate in /CurrencyManagement. Triangulation is not used.");
    }

    private static InvalidOperationException InvalidStoredRate(ExchangeRateDefinition rate, string reason) =>
        new($"Exchange rate {rate.Id} ({rate.FromCurrencyCode} → {rate.ToCurrencyCode}) is invalid because {reason}. Deactivate it and configure a positive representable rate.");
}
