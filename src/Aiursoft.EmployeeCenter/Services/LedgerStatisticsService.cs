using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services;

/// <summary>
/// Service for computing ledger statistics: monthly chart data, flow summaries,
/// burn rate, runway, and inflow/outflow distributions.
/// </summary>
public class LedgerStatisticsService(EmployeeCenterDbContext dbContext, LedgerBalanceService balanceService)
{
    // ────────────────────────────────────────────
    //  Monthly chart data (line chart – 12 months)
    // ────────────────────────────────────────────

    /// <summary>
    /// Returns monthly inflow/outflow arrays (12 elements each) for the given year.
    /// When <paramref name="accountId"/> is specified, inflow = money entering that account,
    /// outflow = money leaving that account.
    /// When <paramref name="accountId"/> is null, inflow = company-wide net Income
    /// (Income outflows minus reversals returning to Income) and outflow = company-wide net Expense
    /// (Expense inflows minus reversals/rebates leaving Expense), both converted to base currency
    /// via <paramref name="rates"/>.
    /// </summary>
    public async Task<MonthlyChartData> GetMonthlyChartDataAsync(
        int entityId, int? accountId, int year, Dictionary<string, decimal> rates)
    {
        var yearStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var yearEnd = yearStart.AddYears(1);

        var chartInflow = new decimal[12];
        var chartOutflow = new decimal[12];

        if (accountId.HasValue)
        {
            var inflowRows = await dbContext.Transactions
                .Where(t => t.DestinationAccountId == accountId && t.TransactionTime >= yearStart && t.TransactionTime < yearEnd)
                .Select(t => new { t.TransactionTime, ConvertedAmount = t.Amount * t.ExchangeRate })
                .AsNoTracking()
                .ToListAsync();

            foreach (var g in inflowRows.GroupBy(t => t.TransactionTime.Month))
                chartInflow[g.Key - 1] = g.Sum(t => t.ConvertedAmount);

            var outflowRows = await dbContext.Transactions
                .Where(t => t.SourceAccountId == accountId && t.TransactionTime >= yearStart && t.TransactionTime < yearEnd)
                .Select(t => new { t.TransactionTime, t.Amount })
                .AsNoTracking()
                .ToListAsync();

            foreach (var g in outflowRows.GroupBy(t => t.TransactionTime.Month))
                chartOutflow[g.Key - 1] = g.Sum(t => t.Amount);
        }
        else
        {
            var inflowRows = await dbContext.Transactions
                .Where(t => t.SourceAccount!.CompanyEntityId == entityId &&
                            t.SourceAccount!.AccountType == FinanceAccountType.Income &&
                            t.TransactionTime >= yearStart && t.TransactionTime < yearEnd)
                .Select(t => new { t.TransactionTime, t.SourceAccount!.Currency, t.Amount })
                .AsNoTracking()
                .ToListAsync();

            foreach (var g in inflowRows.GroupBy(t => new { t.TransactionTime.Month, t.Currency }))
                chartInflow[g.Key.Month - 1] += g.Sum(t => t.Amount) * rates.GetValueOrDefault(g.Key.Currency, 1);

            var incomeReversalRows = await dbContext.Transactions
                .Where(t => t.DestinationAccount!.CompanyEntityId == entityId &&
                            t.DestinationAccount!.AccountType == FinanceAccountType.Income &&
                            t.TransactionTime >= yearStart && t.TransactionTime < yearEnd)
                .Select(t => new { t.TransactionTime, t.DestinationAccount!.Currency, ConvertedAmount = t.Amount * t.ExchangeRate })
                .AsNoTracking()
                .ToListAsync();

            foreach (var g in incomeReversalRows.GroupBy(t => new { t.TransactionTime.Month, t.Currency }))
                chartInflow[g.Key.Month - 1] -= g.Sum(t => t.ConvertedAmount) * rates.GetValueOrDefault(g.Key.Currency, 1);

            var outflowRows = await dbContext.Transactions
                .Where(t => t.DestinationAccount!.CompanyEntityId == entityId &&
                            t.DestinationAccount!.AccountType == FinanceAccountType.Expense &&
                            t.TransactionTime >= yearStart && t.TransactionTime < yearEnd)
                .Select(t => new { t.TransactionTime, t.DestinationAccount!.Currency, ConvertedAmount = t.Amount * t.ExchangeRate })
                .AsNoTracking()
                .ToListAsync();

            foreach (var g in outflowRows.GroupBy(t => new { t.TransactionTime.Month, t.Currency }))
                chartOutflow[g.Key.Month - 1] += g.Sum(t => t.ConvertedAmount) * rates.GetValueOrDefault(g.Key.Currency, 1);

            var expenseReversalRows = await dbContext.Transactions
                .Where(t => t.SourceAccount!.CompanyEntityId == entityId &&
                            t.SourceAccount!.AccountType == FinanceAccountType.Expense &&
                            t.TransactionTime >= yearStart && t.TransactionTime < yearEnd)
                .Select(t => new { t.TransactionTime, t.SourceAccount!.Currency, t.Amount })
                .AsNoTracking()
                .ToListAsync();

            foreach (var g in expenseReversalRows.GroupBy(t => new { t.TransactionTime.Month, t.Currency }))
                chartOutflow[g.Key.Month - 1] -= g.Sum(t => t.Amount) * rates.GetValueOrDefault(g.Key.Currency, 1);
        }

        return new MonthlyChartData
        {
            Labels = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"],
            InflowData = chartInflow,
            OutflowData = chartOutflow,
        };
    }

    // ────────────────────────────────────────────
    //  Asset & Liability trend (Balance Sheet view)
    // ────────────────────────────────────────────

    /// <summary>
    /// Returns end-of-month assets and liabilities (13 points: Initial + 12 months),
    /// converted to base currency via <paramref name="rates"/>. When
    /// <paramref name="assetAccountId"/> is specified, only that asset account is
    /// included in the asset series; the liability series remains company-wide.
    /// Uses sliding-window accumulation: opening balance via <see cref="LedgerBalanceService"/>,
    /// then adds monthly deltas computed from a single full-year transaction query.
    /// </summary>
    public async Task<AssetTrendData> GetMonthlyAssetTrendAsync(
        int entityId, int year, Dictionary<string, decimal> rates, int? assetAccountId = null)
    {
        var yearStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var yearEnd = yearStart.AddYears(1);

        // Phase 1: Opening balances as of Jan 1
        var openingBalances = await balanceService.GetAccountBalancesAsync(entityId, yearStart);
        var openingAssets = openingBalances
            .Where(a => a.Account.AccountType == FinanceAccountType.Asset &&
                        (!assetAccountId.HasValue || a.Account.Id == assetAccountId.Value))
            .Sum(a => a.Balance * rates.GetValueOrDefault(a.Account.Currency, 1));
        var openingLiabilities = openingBalances
            .Where(a => a.Account.AccountType == FinanceAccountType.Liability)
            .Sum(a => a.Balance * rates.GetValueOrDefault(a.Account.Currency, 1));

        // Phase 2: All transactions that touch this entity in the year.
                //
                // We split into TWO queries (source-side + dest-side) to avoid the Pomelo MySQL
                // SqlNullabilityProcessor bug that crashes with "Unhandled expression
                // MySqlComplexFunctionArgumentExpression" when OR conditions on navigation
                // properties (e.g. SourceAccount || DestinationAccount) coexist with
                // DateTime range comparisons in the same expression tree.
                //
                // AccountType filtering is done in-memory in Phase 3 for the same reason.
                // Keep TransactionTime.Month out of the SQL projection too: Pomelo produces a
                // MySqlComplexFunctionArgumentExpression that EF's SqlNullabilityProcessor
                // cannot handle. Extract the month after materializing the rows instead.
                //
                // Query A: transactions where THIS entity owns the source account.
                var sourceTx = await dbContext.Transactions
                    .Where(t => t.SourceAccount!.CompanyEntityId == entityId)
                    .Where(t => t.TransactionTime >= yearStart && t.TransactionTime < yearEnd)
                    .Select(t => new YearTxRow
                    {
                        TransactionTime = t.TransactionTime,
                        SourceAccountId = t.SourceAccountId,
                        DestAccountId = t.DestinationAccountId,
                        SourceType = t.SourceAccount!.AccountType,
                        SourceEntityId = t.SourceAccount.CompanyEntityId,
                        DestType = t.DestinationAccount!.AccountType,
                        DestEntityId = t.DestinationAccount.CompanyEntityId,
                        Amount = t.Amount,
                        ExchangeRate = t.ExchangeRate,
                        SourceCurrency = t.SourceAccount!.Currency,
                        DestCurrency = t.DestinationAccount!.Currency,
                    })
                    .AsNoTracking()
                    .ToListAsync();

                // Query B: transactions where THIS entity owns the destination account
                // but NOT the source account (to avoid double-counting internal transfers
                // already captured in Query A).
                var destTx = await dbContext.Transactions
                    .Where(t => t.DestinationAccount!.CompanyEntityId == entityId
                                && t.SourceAccount!.CompanyEntityId != entityId)
                    .Where(t => t.TransactionTime >= yearStart && t.TransactionTime < yearEnd)
                    .Select(t => new YearTxRow
                    {
                        TransactionTime = t.TransactionTime,
                        SourceAccountId = t.SourceAccountId,
                        DestAccountId = t.DestinationAccountId,
                        SourceType = t.SourceAccount!.AccountType,
                        SourceEntityId = t.SourceAccount.CompanyEntityId,
                        DestType = t.DestinationAccount!.AccountType,
                        DestEntityId = t.DestinationAccount.CompanyEntityId,
                        Amount = t.Amount,
                        ExchangeRate = t.ExchangeRate,
                        SourceCurrency = t.SourceAccount!.Currency,
                        DestCurrency = t.DestinationAccount!.Currency,
                    })
                    .AsNoTracking()
                    .ToListAsync();

                var yearTransactions = sourceTx.Concat(destTx).ToList();

        // Phase 3: Monthly deltas + cumulative.
        // Future months in the current year get null — Chart.js naturally breaks the line
        // instead of drawing a misleading horizontal flatline.
        var labels = new string[13];
        labels[0] = "Initial";
        for (var m = 1; m <= 12; m++) labels[m] = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedMonthName(m);

        var assetData = new decimal?[13];
        var liabilityData = new decimal?[13];
        assetData[0] = Math.Round(openingAssets, 2);
        liabilityData[0] = Math.Round(openingLiabilities, 2);

        var utcNow = DateTime.UtcNow;
        var currentYear = utcNow.Year;
        var currentMonth = utcNow.Month;

        for (var m = 1; m <= 12; m++)
        {
            // Future months (only applicable when viewing the current year)
            if (year == currentYear && m > currentMonth)
            {
                assetData[m] = null;
                liabilityData[m] = null;
                continue;
            }

            var monthTx = yearTransactions.Where(t => t.TransactionTime.Month == m).ToList();

            var assetDelta = 0m;
            var liabilityDelta = 0m;

            foreach (var t in monthTx)
            {
                var sourceRate = rates.GetValueOrDefault(t.SourceCurrency, 1);
                var destConverted = t.Amount * t.ExchangeRate * rates.GetValueOrDefault(t.DestCurrency, 1);
                var sourceConverted = t.Amount * sourceRate;

                // Asset: balance = dest inflows − source outflows (only when THIS entity owns the account)
                if (t.DestType == FinanceAccountType.Asset && t.DestEntityId == entityId &&
                    (!assetAccountId.HasValue || t.DestAccountId == assetAccountId.Value))
                    assetDelta += destConverted;
                if (t.SourceType == FinanceAccountType.Asset && t.SourceEntityId == entityId &&
                    (!assetAccountId.HasValue || t.SourceAccountId == assetAccountId.Value))
                    assetDelta -= sourceConverted;

                // Liability: balance = source outflows − dest inflows (only when THIS entity owns the account)
                if (t.SourceType == FinanceAccountType.Liability && t.SourceEntityId == entityId)
                    liabilityDelta += sourceConverted;
                if (t.DestType == FinanceAccountType.Liability && t.DestEntityId == entityId)
                    liabilityDelta -= destConverted;
            }

            assetData[m] = Math.Round(assetData[m - 1]!.Value + assetDelta, 2);
            liabilityData[m] = Math.Round(liabilityData[m - 1]!.Value + liabilityDelta, 2);
        }

        return new AssetTrendData
        {
            Labels = labels,
            AssetData = assetData,
            LiabilityData = liabilityData,
        };
    }

    // ────────────────────────────────────
    //  Flow summary (total inflow/outflow)
    // ────────────────────────────────────

    /// <summary>
    /// Computes total inflow and outflow for a period without truncating by transaction count.
    /// For a specific account: inflow = money entering, outflow = money leaving.
    /// For company-wide: inflow = net Income (Income outflows minus reversals returning to Income),
    /// outflow = net Expense (Expense inflows minus reversals/rebates leaving Expense),
    /// both converted to base currency.
    /// </summary>
    public async Task<FlowSummary> GetFlowSummaryAsync(
        int entityId, int? accountId, DateTime startTime, DateTime endTime, Dictionary<string, decimal> rates)
    {
        decimal totalInflow;
        decimal totalOutflow;

        if (accountId.HasValue)
        {
            var inflowAmounts = await dbContext.Transactions
                .Where(t => t.DestinationAccountId == accountId &&
                            t.DestinationAccount!.CompanyEntityId == entityId &&
                            t.TransactionTime >= startTime && t.TransactionTime < endTime)
                .Select(t => t.Amount * t.ExchangeRate)
                .ToListAsync();

            var outflowAmounts = await dbContext.Transactions
                .Where(t => t.SourceAccountId == accountId &&
                            t.SourceAccount!.CompanyEntityId == entityId &&
                            t.TransactionTime >= startTime && t.TransactionTime < endTime)
                .Select(t => t.Amount)
                .ToListAsync();

            totalInflow = inflowAmounts.Sum();
            totalOutflow = outflowAmounts.Sum();
        }
        else
        {
            var incomeByCurrency = await dbContext.Transactions
                .Where(t => t.SourceAccount!.CompanyEntityId == entityId &&
                            t.SourceAccount!.AccountType == FinanceAccountType.Income &&
                            t.TransactionTime >= startTime && t.TransactionTime < endTime)
                .GroupBy(t => t.SourceAccount!.Currency)
                .Select(g => new { Currency = g.Key, Sum = g.Sum(t => t.Amount) })
                .ToListAsync();

            var incomeReversalByCurrency = await dbContext.Transactions
                .Where(t => t.DestinationAccount!.CompanyEntityId == entityId &&
                            t.DestinationAccount!.AccountType == FinanceAccountType.Income &&
                            t.TransactionTime >= startTime && t.TransactionTime < endTime)
                .GroupBy(t => t.DestinationAccount!.Currency)
                .Select(g => new { Currency = g.Key, Sum = g.Sum(t => t.Amount * t.ExchangeRate) })
                .ToListAsync();

            var expenseByCurrency = await dbContext.Transactions
                .Where(t => t.DestinationAccount!.CompanyEntityId == entityId &&
                            t.DestinationAccount!.AccountType == FinanceAccountType.Expense &&
                            t.TransactionTime >= startTime && t.TransactionTime < endTime)
                .GroupBy(t => t.DestinationAccount!.Currency)
                .Select(g => new { Currency = g.Key, Sum = g.Sum(t => t.Amount * t.ExchangeRate) })
                .ToListAsync();

            var expenseReversalByCurrency = await dbContext.Transactions
                .Where(t => t.SourceAccount!.CompanyEntityId == entityId &&
                            t.SourceAccount!.AccountType == FinanceAccountType.Expense &&
                            t.TransactionTime >= startTime && t.TransactionTime < endTime)
                .GroupBy(t => t.SourceAccount!.Currency)
                .Select(g => new { Currency = g.Key, Sum = g.Sum(t => t.Amount) })
                .ToListAsync();

            totalInflow =
                incomeByCurrency.Sum(x => x.Sum * rates.GetValueOrDefault(x.Currency, 1)) -
                incomeReversalByCurrency.Sum(x => x.Sum * rates.GetValueOrDefault(x.Currency, 1));

            totalOutflow =
                expenseByCurrency.Sum(x => x.Sum * rates.GetValueOrDefault(x.Currency, 1)) -
                expenseReversalByCurrency.Sum(x => x.Sum * rates.GetValueOrDefault(x.Currency, 1));
        }

        return new FlowSummary
        {
            TotalInflow = totalInflow,
            TotalOutflow = totalOutflow,
        };
    }

    // ────────────────────────────
    //  Recent transactions
    // ────────────────────────────

    /// <summary>
    /// Returns the most recent transactions for the given entity/account within the time range.
    /// </summary>
    public async Task<List<Transaction>> GetRecentTransactionsAsync(
        int entityId, int? accountId, DateTime startTime, DateTime endTime, int limit = 100)
    {
        return await GetRecentTransactionsQueryBase(entityId, accountId, startTime, endTime)
            .OrderByDescending(t => t.TransactionTime)
            .Take(limit)
            .ToListAsync();
    }

    // ────────────────────────────────────
    //  Burn rate & runway
    // ────────────────────────────────────

    /// <summary>
    /// Calculates the monthly burn rate (net Expense in the last 30 days, subtracting expense reversals/rebates),
    /// converted to base currency.
    /// </summary>
    public async Task<decimal> GetBurnRateAsync(int entityId, Dictionary<string, decimal> rates)
    {
        var thirtyDaysAgo = DateTime.UtcNow.AddDays(-30);
        var burnByCurrency = await dbContext.Transactions
            .Where(t => t.DestinationAccount!.CompanyEntityId == entityId &&
                        t.DestinationAccount!.AccountType == FinanceAccountType.Expense &&
                        t.TransactionTime >= thirtyDaysAgo)
            .GroupBy(t => t.DestinationAccount!.Currency)
            .Select(g => new { Currency = g.Key, Sum = g.Sum(t => t.Amount * t.ExchangeRate) })
            .ToListAsync();

        var reversalByCurrency = await dbContext.Transactions
            .Where(t => t.SourceAccount!.CompanyEntityId == entityId &&
                        t.SourceAccount!.AccountType == FinanceAccountType.Expense &&
                        t.TransactionTime >= thirtyDaysAgo)
            .GroupBy(t => t.SourceAccount!.Currency)
            .Select(g => new { Currency = g.Key, Sum = g.Sum(t => t.Amount) })
            .ToListAsync();

        return burnByCurrency.Sum(b => b.Sum * rates.GetValueOrDefault(b.Currency, 1)) -
               reversalByCurrency.Sum(b => b.Sum * rates.GetValueOrDefault(b.Currency, 1));
    }

    /// <summary>
    /// Calculates runway in months: totalAssets / burnRate.
    /// Returns null when burn rate is zero (infinite runway).
    /// </summary>
    public static decimal? CalculateRunway(decimal totalAssetsToRun, decimal burnRate)
    {
        return burnRate > 0 ? totalAssetsToRun / burnRate : null;
    }

    // ──────────────────────────────────────
    //  Inflow / outflow distribution (pie)
    // ──────────────────────────────────────

    /// <summary>
    /// Returns the inflow and outflow distributions for a specific account, grouped by counterparty account name.
    /// Only meaningful when a specific account is selected.
    /// </summary>
    public async Task<FlowDistribution> GetFlowDistributionAsync(
        int entityId, int accountId, DateTime startTime, DateTime endTime)
    {
        var transactions = await GetRecentTransactionsQueryBase(entityId, accountId, startTime, endTime)
            .OrderByDescending(t => t.TransactionTime)
            .Take(100)
            .ToListAsync();

        return new FlowDistribution
        {
            InflowDistribution = transactions
                .Where(t => t.DestinationAccountId == accountId)
                .GroupBy(t => t.SourceAccount?.AccountName ?? "Unknown")
                .ToDictionary(g => g.Key, g => g.Sum(t => t.Amount * t.ExchangeRate)),

            OutflowDistribution = transactions
                .Where(t => t.SourceAccountId == accountId)
                .GroupBy(t => t.DestinationAccount?.AccountName ?? "Unknown")
                .ToDictionary(g => g.Key, g => g.Sum(t => t.Amount)),
        };
    }

    // ──────────────────
    //  Private helpers
    // ──────────────────

    private IQueryable<Transaction> GetRecentTransactionsQueryBase(
        int entityId, int? accountId, DateTime startTime, DateTime endTime)
    {
        var query = dbContext.Transactions
            .Include(t => t.SourceAccount)
            .Include(t => t.DestinationAccount)
            .Where(t => t.SourceAccount!.CompanyEntityId == entityId || t.DestinationAccount!.CompanyEntityId == entityId);

        if (accountId.HasValue)
        {
            query = query.Where(t => t.SourceAccountId == accountId || t.DestinationAccountId == accountId);
        }

        query = query.Where(t => t.TransactionTime >= startTime && t.TransactionTime < endTime);

        return query;
    }
}

// ──────────────
//  Result DTOs
// ──────────────

public class MonthlyChartData
{
    public required string[] Labels { get; init; }
    public required decimal[] InflowData { get; init; }
    public required decimal[] OutflowData { get; init; }
}

/// <summary>
/// Intermediate row projected by the two Phase 2 queries in GetMonthlyAssetTrendAsync.
/// Not mapped to the database — used only to unify source-side and dest-side results.
/// </summary>
internal class YearTxRow
{
    public DateTime TransactionTime { get; init; }
    public int SourceAccountId { get; init; }
    public int DestAccountId { get; init; }
    public FinanceAccountType SourceType { get; init; }
    public int SourceEntityId { get; init; }
    public FinanceAccountType DestType { get; init; }
    public int DestEntityId { get; init; }
    public decimal Amount { get; init; }
    public decimal ExchangeRate { get; init; }
    public string SourceCurrency { get; init; } = string.Empty;
    public string DestCurrency { get; init; } = string.Empty;
}

public class AssetTrendData
{
    public required string[] Labels { get; init; }
    public required decimal?[] AssetData { get; init; }
    public required decimal?[] LiabilityData { get; init; }
}

public class FlowSummary
{
    public decimal TotalInflow { get; init; }
    public decimal TotalOutflow { get; init; }
}

public class FlowDistribution
{
    public Dictionary<string, decimal> InflowDistribution { get; init; } = new();
    public Dictionary<string, decimal> OutflowDistribution { get; init; } = new();
}
