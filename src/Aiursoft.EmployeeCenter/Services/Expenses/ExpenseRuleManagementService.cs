using System.Globalization;
using System.Text.RegularExpressions;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

public class ExpenseRuleManagementService(
    EmployeeCenterDbContext dbContext,
    AuditService auditService,
    OutboxService outboxService,
    CurrencyService currencyService) : IScopedDependency
{
    private static readonly Regex StableKey = new("^[A-Z][A-Z0-9_]{0,49}$", RegexOptions.CultureInvariant);
    public const string CompanyLockSql = "UPDATE CompanyEntities SET UpdateTime = UpdateTime WHERE Id = {0}";

    public async Task<ExpenseDetailDefinition> CreateDefinitionAsync(
        int companyEntityId, string categoryCode, string key, string displayName,
        ExpenseFieldDataType dataType, bool isRequired, int? maxLength, DateTime effectiveFrom,
        User actor, CancellationToken cancellationToken = default)
    {
        var category = categoryCode.Trim();
        var normalizedKey = key.Trim().ToUpperInvariant();
        if (category != ExpenseCategoryCodes.ProjectPurchase) throw new InvalidOperationException("Dynamic definitions are limited to ProjectPurchase.");
        if (!StableKey.IsMatch(normalizedKey)) throw new InvalidOperationException("Definition key must be a stable uppercase identifier.");
        if (!Enum.IsDefined(dataType) || string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 100)
            throw new InvalidOperationException("Definition type and display name are invalid.");
        if (dataType == ExpenseFieldDataType.Text && maxLength is not (>= 1 and <= 1000))
            throw new InvalidOperationException("Text definitions require a maximum length from 1 to 1000.");
        if (dataType != ExpenseFieldDataType.Text && maxLength.HasValue)
            throw new InvalidOperationException("Only text definitions use a maximum length.");
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken)
            : null;
        if (dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Expense rule creation serialization requires an active transaction.");
        try
        {
            await LockAndValidateCompanyAsync(companyEntityId, cancellationToken);
            var startsAt = effectiveFrom.Date;
            var overlaps = await dbContext.ExpenseDetailDefinitions.AnyAsync(value => value.CompanyEntityId == companyEntityId &&
                value.CategoryCode == category && value.Key == normalizedKey &&
                (!value.EffectiveTo.HasValue || value.EffectiveTo.Value >= startsAt), cancellationToken);
            if (overlaps) throw new InvalidOperationException("A definition with this key overlaps the effective date.");
            var definition = new ExpenseDetailDefinition
            {
                CompanyEntityId = companyEntityId, CategoryCode = category, Key = normalizedKey,
                DisplayName = displayName.Trim(), DataType = dataType, IsRequired = isRequired,
                MaxLength = maxLength, EffectiveFrom = startsAt
            };
            dbContext.ExpenseDetailDefinitions.Add(definition);
            await dbContext.SaveChangesAsync(cancellationToken);
            auditService.Append("ExpenseDetailDefinition", definition.Id.ToString(), "Created", actor, after: new { companyEntityId, category, normalizedKey, dataType, isRequired, maxLength });
            outboxService.Enqueue("ExpenseDetailDefinitionCreated", new { definition.Id, companyEntityId, normalizedKey });
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return definition;
        }
        catch (Exception exception) when (IsControlledConcurrencyFailure(exception))
        {
            throw new InvalidOperationException("A concurrent expense rule change prevented creation. Reload and try again.", exception);
        }
    }

    public async Task DeactivateDefinitionAsync(long id, long expectedVersion, DateTime effectiveTo, User actor, CancellationToken cancellationToken = default)
    {
        var definition = await dbContext.ExpenseDetailDefinitions.SingleOrDefaultAsync(value => value.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("Expense detail definition not found.");
        if (definition.Version != expectedVersion) throw new DbUpdateConcurrencyException("The definition changed concurrently.");
        if (!definition.IsActive) return;
        var lastEffectiveDate = effectiveTo.Date;
        if (lastEffectiveDate < definition.EffectiveFrom.Date) throw new InvalidOperationException("A definition cannot be deactivated before its effective start.");
        definition.IsActive = false; definition.EffectiveTo = lastEffectiveDate; definition.UpdateTime = DateTime.UtcNow;
        auditService.Append("ExpenseDetailDefinition", id.ToString(), "Deactivated", actor, metadata: new { definition.EffectiveTo });
        outboxService.Enqueue("ExpenseDetailDefinitionDeactivated", new { id });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<ExpenseStandard> CreateStandardAsync(
        int companyEntityId, string categoryCode, string currency, ExpenseLimitBasis limitBasis,
        decimal limitAmount, ExpenseStandardSeverity severity, DateTime effectiveFrom, DateTime? effectiveTo,
        User actor, CancellationToken cancellationToken = default)
    {
        var category = categoryCode.Trim();
        var normalizedCurrency = await currencyService.NormalizeAndValidateAmountAsync(
            currency, limitAmount, "Expense standard limit", cancellationToken: cancellationToken);
        if (!ExpenseStandardPolicy.IsSupportedBasis(category, limitBasis) || !Enum.IsDefined(severity))
            throw new InvalidOperationException("Select a supported expense category and compatible limit basis.");
        if (effectiveTo.HasValue && effectiveTo.Value.Date < effectiveFrom.Date) throw new InvalidOperationException("Effective end cannot precede the start.");
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken)
            : null;
        if (dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Expense rule creation serialization requires an active transaction.");
        try
        {
            await LockAndValidateCompanyAsync(companyEntityId, cancellationToken);
            var from = effectiveFrom.Date;
            var to = effectiveTo?.Date;
            var overlapping = await dbContext.ExpenseStandards.AnyAsync(value => value.CompanyEntityId == companyEntityId &&
                value.CategoryCode == category && value.Currency == normalizedCurrency &&
                value.EffectiveFrom <= (to ?? DateTime.MaxValue) &&
                (!value.EffectiveTo.HasValue || value.EffectiveTo.Value >= from), cancellationToken);
            if (overlapping) throw new InvalidOperationException("An expense standard overlaps this effective period.");
            var ruleVersion = (await dbContext.ExpenseStandards.Where(value => value.CompanyEntityId == companyEntityId &&
                value.CategoryCode == category && value.Currency == normalizedCurrency).MaxAsync(value => (long?)value.RuleVersion, cancellationToken) ?? 0) + 1;
            var standard = new ExpenseStandard
            {
                CompanyEntityId = companyEntityId, CategoryCode = category, Currency = normalizedCurrency,
                LimitBasis = limitBasis, LimitAmount = limitAmount, Severity = severity,
                EffectiveFrom = from, EffectiveTo = to, RuleVersion = ruleVersion,
                CreatedById = actor.Id, CreatedByDisplayName = actor.DisplayName
            };
            dbContext.ExpenseStandards.Add(standard);
            await dbContext.SaveChangesAsync(cancellationToken);
            auditService.Append("ExpenseStandard", standard.Id.ToString(), "Created", actor, after: new { companyEntityId, category, normalizedCurrency, limitBasis, limitAmount, severity, ruleVersion });
            outboxService.Enqueue("ExpenseStandardCreated", new { standard.Id, ruleVersion });
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return standard;
        }
        catch (Exception exception) when (IsControlledConcurrencyFailure(exception))
        {
            throw new InvalidOperationException("A concurrent expense rule change prevented creation. Reload and try again.", exception);
        }
    }

    public async Task DeactivateStandardAsync(long id, long expectedVersion, User actor, CancellationToken cancellationToken = default)
    {
        var standard = await dbContext.ExpenseStandards.SingleOrDefaultAsync(value => value.Id == id, cancellationToken)
            ?? throw new KeyNotFoundException("Expense standard not found.");
        if (standard.Version != expectedVersion) throw new DbUpdateConcurrencyException("The standard changed concurrently.");
        if (!standard.IsActive) return;
        var lastEffectiveDate = DateTime.UtcNow.Date;
        if (lastEffectiveDate < standard.EffectiveFrom.Date)
            throw new InvalidOperationException("A standard cannot be deactivated before its effective start.");
        standard.IsActive = false;
        standard.EffectiveTo = !standard.EffectiveTo.HasValue || lastEffectiveDate < standard.EffectiveTo.Value.Date
            ? lastEffectiveDate
            : standard.EffectiveTo.Value.Date;
        standard.UpdateTime = DateTime.UtcNow;
        auditService.Append("ExpenseStandard", id.ToString(), "Deactivated", actor, metadata: new { standard.EffectiveTo });
        outboxService.Enqueue("ExpenseStandardDeactivated", new { id });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task LockAndValidateCompanyAsync(int companyEntityId, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            if (!await dbContext.CompanyEntities.AnyAsync(value => value.Id == companyEntityId, cancellationToken))
                throw new InvalidOperationException("Select an existing company entity.");
            return;
        }
        var affected = await dbContext.Database.ExecuteSqlRawAsync(CompanyLockSql, [companyEntityId], cancellationToken);
        if (affected != 1) throw new InvalidOperationException("Select an existing company entity.");
    }

    private static bool IsControlledConcurrencyFailure(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            if (current is DbUpdateException or DbUpdateConcurrencyException) return true;
            if (current.GetType().FullName == "MySqlConnector.MySqlException")
            {
                var number = current.GetType().GetProperty("Number")?.GetValue(current);
                if (number is int error && error is 1205 or 1213 or 3572) return true;
            }
        }
        return false;
    }

    public static ExpenseDetailValue ParseValue(ExpenseDetailDefinition definition, long itemId, string? input)
    {
        var text = input?.Trim();
        if (definition.IsRequired && string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException($"{definition.DisplayName} is required.");
        var value = new ExpenseDetailValue { ExpenseItemId = itemId, DefinitionId = definition.Id };
        if (string.IsNullOrWhiteSpace(text)) return value;
        switch (definition.DataType)
        {
            case ExpenseFieldDataType.Text:
                if (text.Length > definition.MaxLength) throw new InvalidOperationException($"{definition.DisplayName} exceeds its maximum length.");
                value.TextValue = text; break;
            case ExpenseFieldDataType.Integer:
                if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)) throw new InvalidOperationException($"{definition.DisplayName} must be an integer.");
                value.IntegerValue = integer; break;
            case ExpenseFieldDataType.Decimal:
                if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)) throw new InvalidOperationException($"{definition.DisplayName} must be a decimal.");
                value.DecimalValue = number; break;
            case ExpenseFieldDataType.Date:
                if (!DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) throw new InvalidOperationException($"{definition.DisplayName} must be a date.");
                value.DateValue = date.Date; break;
            case ExpenseFieldDataType.Boolean:
                if (!bool.TryParse(text, out var boolean)) throw new InvalidOperationException($"{definition.DisplayName} must be true or false.");
                value.BooleanValue = boolean; break;
            default: throw new InvalidOperationException("Unsupported dynamic expense field type.");
        }
        return value;
    }
}
