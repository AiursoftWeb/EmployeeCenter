using System.Data;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Currencies;

public class CurrencyManagementService(
    EmployeeCenterDbContext dbContext,
    AuditService auditService,
    OutboxService outboxService) : IScopedDependency
{
    public async Task<CurrencyDefinition> CreateCurrencyAsync(
        string code,
        string name,
        string symbol,
        int decimalPlaces,
        int displayOrder,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var normalized = CurrencyService.NormalizeCode(code);
        if (await dbContext.CurrencyDefinitions.AnyAsync(currency => currency.Code == normalized, cancellationToken))
            throw new InvalidOperationException($"Currency {normalized} already exists.");
        var currency = new CurrencyDefinition
        {
            Code = normalized,
            Name = Clean(name, 100, "Currency name"),
            Symbol = Clean(symbol, 10, "Currency symbol"),
            DecimalPlaces = ValidateDecimalPlaces(decimalPlaces),
            DisplayOrder = displayOrder,
            CreatedById = actor.Id,
            CreatedByDisplayName = actor.DisplayName,
            UpdatedById = actor.Id,
            UpdatedByDisplayName = actor.DisplayName
        };
        dbContext.CurrencyDefinitions.Add(currency);
        auditService.Append("CurrencyDefinition", normalized, "Created", actor, after: currency);
        outboxService.Enqueue("CurrencyDefinitionCreated", new { currency.Code });
        await dbContext.SaveChangesAsync(cancellationToken);
        return currency;
    }

    public async Task UpdateCurrencyAsync(
        string code,
        long expectedVersion,
        string name,
        string symbol,
        int decimalPlaces,
        int displayOrder,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var normalized = CurrencyService.NormalizeCode(code);
        var currency = await dbContext.CurrencyDefinitions.SingleOrDefaultAsync(value => value.Code == normalized, cancellationToken)
            ?? throw new KeyNotFoundException("Currency not found.");
        if (currency.Version != expectedVersion) throw new DbUpdateConcurrencyException("The currency changed concurrently.");
        ValidateDecimalPlaces(decimalPlaces);
        if (currency.DecimalPlaces != decimalPlaces)
            throw new InvalidOperationException("Decimal places are immutable after currency creation. Create a new currency code for a different precision.");
        var before = new { currency.Name, currency.Symbol, currency.DecimalPlaces, currency.DisplayOrder };
        currency.Name = Clean(name, 100, "Currency name");
        currency.Symbol = Clean(symbol, 10, "Currency symbol");
        currency.DisplayOrder = displayOrder;
        currency.UpdateTime = DateTime.UtcNow;
        currency.UpdatedById = actor.Id;
        currency.UpdatedByDisplayName = actor.DisplayName;
        auditService.Append("CurrencyDefinition", normalized, "Updated", actor, before, new
        {
            currency.Name, currency.Symbol, currency.DecimalPlaces, currency.DisplayOrder
        });
        outboxService.Enqueue("CurrencyDefinitionUpdated", new { currency.Code, currency.Version });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public Task DeactivateCurrencyAsync(string code, long expectedVersion, User actor, CancellationToken cancellationToken = default) =>
        SetCurrencyStateAsync(code, expectedVersion, false, actor, cancellationToken);

    public Task ReactivateCurrencyAsync(string code, long expectedVersion, User actor, CancellationToken cancellationToken = default) =>
        SetCurrencyStateAsync(code, expectedVersion, true, actor, cancellationToken);

    private async Task SetCurrencyStateAsync(
        string code,
        long expectedVersion,
        bool isActive,
        User actor,
        CancellationToken cancellationToken)
    {
        var normalized = CurrencyService.NormalizeCode(code);
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;
        var lockedCurrencies = await LockCurrencyRowsAsync([normalized], cancellationToken);
        var currency = lockedCurrencies.SingleOrDefault()
            ?? throw new KeyNotFoundException("Currency not found.");
        if (currency.Version - 1 != expectedVersion) throw new DbUpdateConcurrencyException("The currency changed concurrently.");
        if (currency.IsActive == isActive)
        {
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return;
        }
        currency.IsActive = isActive;
        currency.UpdateTime = DateTime.UtcNow;
        currency.UpdatedById = actor.Id;
        currency.UpdatedByDisplayName = actor.DisplayName;
        if (!isActive)
        {
            var activeRates = await dbContext.ExchangeRateDefinitions
                .Where(rate => rate.IsActive && (rate.FromCurrencyCode == normalized || rate.ToCurrencyCode == normalized))
                .ToListAsync(cancellationToken);
            foreach (var rate in activeRates)
            {
                rate.IsActive = false;
                rate.DeactivatedAt = DateTime.UtcNow;
                rate.DeactivatedById = actor.Id;
                rate.DeactivatedByDisplayName = actor.DisplayName;
            }
        }
        var action = isActive ? "Reactivated" : "Deactivated";
        auditService.Append("CurrencyDefinition", normalized, action, actor, metadata: new { currency.Version });
        outboxService.Enqueue($"CurrencyDefinition{action}", new { currency.Code, currency.Version });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<ExchangeRateDefinition> CreateRateAsync(
        string fromCurrencyCode,
        string toCurrencyCode,
        decimal rate,
        DateTime effectiveFrom,
        string? source,
        string? note,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var from = CurrencyService.NormalizeCode(fromCurrencyCode);
        var to = CurrencyService.NormalizeCode(toCurrencyCode);
        if (from == to) throw new InvalidOperationException("Same-currency rates are always 1 and cannot be configured.");
        var roundedRate = ValidateRepresentableRate(rate);
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;
        var currencies = await LockCurrencyRowsAsync([from, to], cancellationToken);
        if (currencies.Count != 2)
            throw new InvalidOperationException("Both exchange-rate currencies must exist in Currency Management.");
        var inactive = currencies.FirstOrDefault(currency => !currency.IsActive);
        if (inactive != null)
            throw new InvalidOperationException($"Currency {inactive.Code} is not active. Select an active currency in /CurrencyManagement.");
        var effectiveDate = effectiveFrom.Date;
        if (await dbContext.ExchangeRateDefinitions.AnyAsync(value =>
                value.FromCurrencyCode == from && value.ToCurrencyCode == to && value.EffectiveFrom == effectiveDate,
                cancellationToken))
            throw new InvalidOperationException($"A {from} → {to} rate already exists for {effectiveDate:yyyy-MM-dd}.");
        var definition = new ExchangeRateDefinition
        {
            FromCurrencyCode = from,
            ToCurrencyCode = to,
            Rate = roundedRate,
            EffectiveFrom = effectiveDate,
            Source = CleanOptional(source, 100, "Source"),
            Note = CleanOptional(note, 500, "Note"),
            CreatedById = actor.Id,
            CreatedByDisplayName = actor.DisplayName
        };
        dbContext.ExchangeRateDefinitions.Add(definition);
        auditService.Append("ExchangeRateDefinition", definition.Id.ToString(), "Created", actor, after: new
        {
            definition.FromCurrencyCode,
            definition.ToCurrencyCode,
            definition.Rate,
            definition.EffectiveFrom,
            definition.Source,
            definition.Note
        });
        outboxService.Enqueue("ExchangeRateDefinitionCreated", new { definition.Id });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return definition;
    }

    public async Task DeactivateRateAsync(Guid id, long expectedVersion, User actor, CancellationToken cancellationToken = default)
    {
        var rate = await dbContext.ExchangeRateDefinitions.SingleOrDefaultAsync(value => value.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("Exchange rate not found.");
        if (rate.Version != expectedVersion) throw new DbUpdateConcurrencyException("The exchange rate changed concurrently.");
        if (!rate.IsActive) return;
        rate.IsActive = false;
        rate.DeactivatedAt = DateTime.UtcNow;
        rate.DeactivatedById = actor.Id;
        rate.DeactivatedByDisplayName = actor.DisplayName;
        auditService.Append("ExchangeRateDefinition", rate.Id.ToString(), "Deactivated", actor, metadata: new
        {
            rate.FromCurrencyCode, rate.ToCurrencyCode, rate.Rate, rate.EffectiveFrom
        });
        outboxService.Enqueue("ExchangeRateDefinitionDeactivated", new { rate.Id, rate.Version });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<List<CurrencyDefinition>> LockCurrencyRowsAsync(
        IReadOnlyCollection<string> codes,
        CancellationToken cancellationToken)
    {
        var orderedCodes = codes.Distinct(StringComparer.Ordinal).OrderBy(code => code, StringComparer.Ordinal).ToArray();
        var currencies = await dbContext.CurrencyDefinitions
            .Where(currency => orderedCodes.Contains(currency.Code))
            .OrderBy(currency => currency.Code)
            .ToListAsync(cancellationToken);
        if (!dbContext.Database.IsRelational())
        {
            foreach (var currency in currencies) currency.Version++;
            return currencies;
        }

        foreach (var currency in currencies)
        {
            var expectedVersion = currency.Version;
            var touched = await dbContext.CurrencyDefinitions
                .Where(value => value.Code == currency.Code && value.Version == expectedVersion)
                .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Version, value => value.Version + 1), cancellationToken);
            if (touched != 1) throw new DbUpdateConcurrencyException("A currency changed concurrently. Retry the operation.");
            var versionProperty = dbContext.Entry(currency).Property(value => value.Version);
            currency.Version = expectedVersion + 1;
            versionProperty.OriginalValue = expectedVersion + 1;
        }
        return currencies;
    }

    private static decimal ValidateRepresentableRate(decimal rate)
    {
        const decimal minRate = 0.00000001m;
        const decimal maxRate = 99999999999.99999999m;
        if (rate < minRate || rate > maxRate)
            throw new InvalidOperationException($"Exchange rate must be between {minRate} and {maxRate}.");
        var rounded = decimal.Round(rate, 8, MidpointRounding.AwayFromZero);
        if (rounded <= 0 || rounded > maxRate)
            throw new InvalidOperationException($"Exchange rate must fit decimal(19,8), between 0.00000001 and {maxRate}.");
        var reciprocal = decimal.Round(1m / rounded, 8, MidpointRounding.AwayFromZero);
        if (reciprocal <= 0 || reciprocal > maxRate)
            throw new InvalidOperationException("Exchange rate reciprocal must also fit decimal(19,8) and remain greater than zero after rounding to 8 decimals.");
        return rounded;
    }

    private static int ValidateDecimalPlaces(int decimalPlaces) => decimalPlaces is >= 0 and <= 4
        ? decimalPlaces
        : throw new InvalidOperationException("Decimal places must be between 0 and 4.");

    private static string Clean(string value, int maxLength, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException($"{field} is required.");
        var cleaned = value.Trim();
        return cleaned.Length <= maxLength ? cleaned : throw new InvalidOperationException($"{field} is too long.");
    }

    private static string? CleanOptional(string? value, int maxLength, string field) =>
        string.IsNullOrWhiteSpace(value) ? null : Clean(value, maxLength, field);
}
