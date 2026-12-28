using System.Globalization;
using System.Text;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services;

/// <summary>
/// Shared helpers for ledger period range resolution, accounting period lock enforcement,
/// and RFC-4180 UTF-8 BOM CSV exports (trial balance and chronological journal).
/// </summary>
public static class LedgerAuditHelper
{
    /// <summary>
    /// Resolves a period [StartTime, EndTime) in UTC from either explicit (fromDate, toDate)
    /// or calendar (year, month). Date-only toDate values (00:00:00) are treated as inclusive
    /// of that entire calendar day (endTime = toDate.Date + 1 day).
    /// </summary>
    public static (DateTime StartTime, DateTime EndTime, string? Error) ResolvePeriodRange(
        int? year,
        int? month,
        DateTime? fromDate,
        DateTime? toDate)
    {
        if (fromDate.HasValue || toDate.HasValue)
        {
            if (!fromDate.HasValue || !toDate.HasValue)
            {
                return (default, default, "Both start date and end date must be specified when using a custom date range.");
            }

            var start = NormalizeUtc(fromDate.Value);
            var rawEnd = NormalizeUtc(toDate.Value);
            var end = rawEnd.TimeOfDay == TimeSpan.Zero ? rawEnd.AddDays(1) : rawEnd;
            if (start >= end)
            {
                return (default, default, "Start date must be earlier than or equal to end date.");
            }

            return (start, end, null);
        }

        if (month.HasValue && (month.Value < 1 || month.Value > 12))
        {
            return (default, default, "Month must be between 1 and 12.");
        }

        var resolvedYear = year ?? DateTime.UtcNow.Year;
        if (month.HasValue)
        {
            var start = new DateTime(resolvedYear, month.Value, 1, 0, 0, 0, DateTimeKind.Utc);
            return (start, start.AddMonths(1), null);
        }

        var yearStart = new DateTime(resolvedYear, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return (yearStart, yearStart.AddYears(1), null);
    }

    /// <summary>
    /// Resolves an optional filter range for transaction listing / export where either bound
    /// (or neither) may be specified independently.
    /// </summary>
    public static (DateTime? StartTime, DateTime? EndTime, string? Error) ResolveOptionalFilterRange(
        int? year,
        int? month,
        DateTime? fromDate,
        DateTime? toDate)
    {
        if (fromDate.HasValue || toDate.HasValue)
        {
            DateTime? start = fromDate.HasValue ? NormalizeUtc(fromDate.Value) : null;
            DateTime? end = null;
            if (toDate.HasValue)
            {
                var rawEnd = NormalizeUtc(toDate.Value);
                end = rawEnd.TimeOfDay == TimeSpan.Zero ? rawEnd.AddDays(1) : rawEnd;
            }

            if (start.HasValue && end.HasValue && start.Value >= end.Value)
            {
                return (null, null, "Start date must be earlier than or equal to end date.");
            }

            return (start, end, null);
        }

        if (month.HasValue && !year.HasValue)
        {
            return (null, null, "Year is required when Month is specified.");
        }

        if (month.HasValue && (month.Value < 1 || month.Value > 12))
        {
            return (null, null, "Month must be between 1 and 12.");
        }

        if (!year.HasValue)
        {
            return (null, null, null);
        }

        var (s, e, err) = ResolvePeriodRange(year, month, null, null);
        return (s, e, err);
    }

    /// <summary>
    /// Checks whether any involved company entity has an active accounting lock covering any of the given timestamps.
    /// Returns a clear error message if locked, or null if permitted.
    /// </summary>
    public static async Task<string?> CheckPeriodLockAsync(
        EmployeeCenterDbContext dbContext,
        IEnumerable<int> entityIds,
        params DateTime[] transactionTimes)
    {
        var distinctEntityIds = entityIds.Where(id => id > 0).Distinct().ToList();
        if (distinctEntityIds.Count == 0 || transactionTimes.Length == 0)
        {
            return null;
        }

        var entities = await dbContext.CompanyEntities
            .AsNoTracking()
            .Where(e => distinctEntityIds.Contains(e.Id) && e.LockedBeforeDate != null)
            .Select(e => new { e.Id, e.CompanyName, e.LockedBeforeDate })
            .ToListAsync();

        foreach (var entity in entities)
        {
            var lockDate = NormalizeUtc(entity.LockedBeforeDate!.Value);
            foreach (var txTime in transactionTimes)
            {
                var normalizedTxTime = NormalizeUtc(txTime);
                if (normalizedTxTime < lockDate)
                {
                    return $"Accounting period is locked for '{entity.CompanyName}' before {lockDate:yyyy-MM-dd} UTC. " +
                           $"Transaction date {normalizedTxTime:yyyy-MM-dd HH:mm} UTC cannot be created, modified, or deleted.";
                }
            }
        }

        return null;
    }

    public static byte[] BuildTrialBalanceCsv(
        string baseCurrency,
        IReadOnlyList<LedgerTrialBalanceRowDto> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",",
            "AccountId",
            "AccountName",
            "AccountType",
            "Currency",
            "IsArchived",
            "ExchangeRateToBase",
            "OpeningBalance",
            "PeriodInflow",
            "PeriodOutflow",
            "PeriodNetChange",
            "ClosingBalance",
            $"OpeningBalance ({baseCurrency})",
            $"PeriodInflow ({baseCurrency})",
            $"PeriodOutflow ({baseCurrency})",
            $"ClosingBalance ({baseCurrency})"));

        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(",",
                r.AccountId.ToString(CultureInfo.InvariantCulture),
                CsvEscape(r.AccountName),
                CsvEscape(r.AccountType),
                CsvEscape(r.Currency),
                r.IsArchived ? "true" : "false",
                r.ExchangeRateToBase.ToString("G", CultureInfo.InvariantCulture),
                r.OpeningBalance.ToString("0.00", CultureInfo.InvariantCulture),
                r.PeriodInflow.ToString("0.00", CultureInfo.InvariantCulture),
                r.PeriodOutflow.ToString("0.00", CultureInfo.InvariantCulture),
                r.PeriodNetChange.ToString("0.00", CultureInfo.InvariantCulture),
                r.ClosingBalance.ToString("0.00", CultureInfo.InvariantCulture),
                r.OpeningBalanceInBase.ToString("0.00", CultureInfo.InvariantCulture),
                r.PeriodInflowInBase.ToString("0.00", CultureInfo.InvariantCulture),
                r.PeriodOutflowInBase.ToString("0.00", CultureInfo.InvariantCulture),
                r.ClosingBalanceInBase.ToString("0.00", CultureInfo.InvariantCulture)));
        }

        return EncodeUtf8WithBom(sb.ToString());
    }

    public static byte[] BuildTransactionsCsv(IReadOnlyList<Transaction> transactions)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",",
            "Id",
            "TransactionTimeUtc",
            "Description",
            "Notes",
            "DedupeKey",
            "SourceAccountId",
            "SourceAccountName",
            "SourceAccountType",
            "SourceCurrency",
            "DestinationAccountId",
            "DestinationAccountName",
            "DestinationAccountType",
            "DestinationCurrency",
            "Amount",
            "ExchangeRate",
            "ConvertedAmount",
            "InvoicePath",
            "MT103Path",
            "PaymentVoucherPath"));

        foreach (var t in transactions)
        {
            sb.AppendLine(string.Join(",",
                t.Id.ToString(CultureInfo.InvariantCulture),
                NormalizeUtc(t.TransactionTime).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                CsvEscape(t.Description),
                CsvEscape(t.Notes),
                CsvEscape(t.DedupeKey),
                t.SourceAccountId.ToString(CultureInfo.InvariantCulture),
                CsvEscape(t.SourceAccount?.AccountName),
                CsvEscape(t.SourceAccount?.AccountType.ToString()),
                CsvEscape(t.SourceAccount?.Currency),
                t.DestinationAccountId.ToString(CultureInfo.InvariantCulture),
                CsvEscape(t.DestinationAccount?.AccountName),
                CsvEscape(t.DestinationAccount?.AccountType.ToString()),
                CsvEscape(t.DestinationAccount?.Currency),
                t.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                t.ExchangeRate.ToString("G", CultureInfo.InvariantCulture),
                (t.Amount * t.ExchangeRate).ToString("0.00", CultureInfo.InvariantCulture),
                CsvEscape(t.InvoicePath),
                CsvEscape(t.MT103Path),
                CsvEscape(t.PaymentVoucherPath)));
        }

        return EncodeUtf8WithBom(sb.ToString());
    }

    public static DateTime NormalizeUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };

    private static string CsvEscape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        return value;
    }

    private static byte[] EncodeUtf8WithBom(string content)
    {
        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(content);
        var result = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, result, preamble.Length, body.Length);
        return result;
    }
}
