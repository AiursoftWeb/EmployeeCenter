using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CurrencyViewModels;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Currencies;

public class CurrencyService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public static string NormalizeCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) throw new InvalidOperationException("Select a currency.");
        var normalized = code.Trim().ToUpperInvariant();
        if (normalized.Length > 10 || normalized.Any(character =>
                character is not (>= 'A' and <= 'Z') && character is not (>= '0' and <= '9') && character is not ('_' or '-')))
            throw new InvalidOperationException("Select a valid currency code from Currency Management.");
        return normalized;
    }

    public async Task<string> RequireActiveAsync(string code, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeCode(code);
        if (!await dbContext.CurrencyDefinitions.AsNoTracking()
                .AnyAsync(currency => currency.Code == normalized && currency.IsActive, cancellationToken))
            throw new InvalidOperationException($"Currency {normalized} is not active. Select an active currency in /CurrencyManagement.");
        return normalized;
    }

    public async Task<string> NormalizeAndValidateAmountAsync(
        string currency,
        decimal amount,
        string fieldName,
        bool allowNegative = false,
        bool allowZero = false,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeCode(currency);
        var definition = await dbContext.CurrencyDefinitions.AsNoTracking()
            .SingleOrDefaultAsync(value => value.Code == normalized, cancellationToken)
            ?? throw new InvalidOperationException($"Currency {normalized} does not exist in Currency Management.");
        if (!definition.IsActive)
            throw new InvalidOperationException($"Currency {normalized} is not active. Select an active currency in /CurrencyManagement.");
        ValidateAmount(amount, definition.DecimalPlaces, fieldName, allowNegative, allowZero);
        return normalized;
    }

    public async Task<int> GetDecimalPlacesAsync(string currency, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeCode(currency);
        return await dbContext.CurrencyDefinitions.AsNoTracking()
            .Where(value => value.Code == normalized)
            .Select(value => (int?)value.DecimalPlaces)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Currency {normalized} does not exist in Currency Management.");
    }

    public async Task ValidateAmountScaleAsync(
        string currency,
        decimal amount,
        string fieldName,
        bool allowNegative = false,
        bool allowZero = false,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeCode(currency);
        var definition = await dbContext.CurrencyDefinitions.AsNoTracking()
            .SingleOrDefaultAsync(value => value.Code == normalized, cancellationToken)
            ?? throw new InvalidOperationException($"Currency {normalized} does not exist in Currency Management.");
        ValidateAmount(amount, definition.DecimalPlaces, fieldName, allowNegative, allowZero);
    }

    public static void ValidateAmount(
        decimal amount,
        int decimalPlaces,
        string fieldName,
        bool allowNegative = false,
        bool allowZero = false)
    {
        const decimal max = 999999999999999.9999m;
        if (!allowNegative && amount < 0)
            throw new InvalidOperationException($"{fieldName} cannot be negative.");
        if (!allowZero && amount == 0)
            throw new InvalidOperationException($"{fieldName} must be greater than zero.");
        if (amount is < -max or > max)
            throw new InvalidOperationException($"{fieldName} must fit decimal(19,4).");
        if (decimal.Round(amount, decimalPlaces) != amount)
            throw new InvalidOperationException($"{fieldName} allows at most {decimalPlaces} decimal place{(decimalPlaces == 1 ? "" : "s")} for this currency.");
    }

    public async Task<string> RequireActiveOrUnchangedAsync(
        string code,
        string historicalCode,
        CancellationToken cancellationToken = default)
    {
        if (HistoricalCodesEqual(code, historicalCode)) return historicalCode;
        return await RequireActiveAsync(code, cancellationToken);
    }

    public async Task ValidateAmountScaleOrHistoricalAsync(
        string currency,
        decimal amount,
        string fieldName,
        bool allowNegative = false,
        bool allowZero = false,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeCode(currency);
        var decimalPlaces = await dbContext.CurrencyDefinitions.AsNoTracking()
            .Where(value => value.Code == normalized)
            .Select(value => (int?)value.DecimalPlaces)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Currency {normalized} does not exist in Currency Management.");
        ValidateAmount(amount, decimalPlaces, fieldName, allowNegative, allowZero);
    }

    public async Task<IReadOnlyList<CurrencyOption>> GetOptionsAsync(
        string? historicalCode = null,
        CancellationToken cancellationToken = default)
    {
        var active = await dbContext.CurrencyDefinitions.AsNoTracking()
            .Where(currency => currency.IsActive)
            .OrderBy(currency => currency.DisplayOrder)
            .ThenBy(currency => currency.Code)
            .Select(currency => new CurrencyOption(
                currency.Code,
                currency.Code + " — " + currency.Name + " (" + currency.Symbol + ")",
                true,
                currency.DecimalPlaces,
                currency.Symbol))
            .ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(historicalCode))
        {
            var historicalValue = historicalCode;
            var normalized = TryNormalizeCode(historicalCode);
            if (normalized != null && active.All(option => option.Code != normalized))
            {
                var historical = await dbContext.CurrencyDefinitions.AsNoTracking()
                    .Where(currency => currency.Code == normalized)
                    .Select(currency => new CurrencyOption(
                        currency.Code,
                        currency.Code + " — " + currency.Name + " (" + currency.Symbol + ") — inactive",
                        false,
                        currency.DecimalPlaces,
                        currency.Symbol))
                    .SingleOrDefaultAsync(cancellationToken);
                active.Add(historical ?? new CurrencyOption(historicalValue, historicalValue + " — legacy/inactive", false, 2, string.Empty));
            }
            else if (normalized == null && active.All(option => !HistoricalCodesEqual(option.Code, historicalValue)))
            {
                active.Add(new CurrencyOption(historicalValue, historicalValue + " — legacy/inactive (invalid code)", false, 2, string.Empty));
            }
        }

        return active;
    }

    private static string? TryNormalizeCode(string code)
    {
        try { return NormalizeCode(code); }
        catch (InvalidOperationException) { return null; }
    }

    private static bool HistoricalCodesEqual(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

}
