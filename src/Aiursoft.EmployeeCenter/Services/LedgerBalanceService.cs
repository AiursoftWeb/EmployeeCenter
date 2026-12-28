using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.LedgerViewModels;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services;

/// <summary>
/// Service for calculating account balances based on double-entry bookkeeping.
/// 
/// Accounting rules:
///   - Asset / Expense accounts:  Balance = Σ(destination inflows) − Σ(source outflows)
///   - Liability / Equity / Income accounts: Balance = Σ(source outflows) − Σ(destination inflows)
///
/// "Source outflows" uses the raw Amount (source currency).
/// "Destination inflows" uses Amount × ExchangeRate (destination currency).
/// </summary>
public class LedgerBalanceService(EmployeeCenterDbContext dbContext)
{
    /// <summary>
    /// Calculates the balance for every active (non-archived) account of the given entity,
    /// considering only transactions that occurred strictly before <paramref name="beforeTime"/>.
    /// </summary>
    public async Task<List<AccountWithBalance>> GetAccountBalancesAsync(int entityId, DateTime beforeTime)
    {
        var allActiveAccounts = await dbContext.FinanceAccounts
            .Where(a => a.CompanyEntityId == entityId && !a.IsArchived)
            .ToListAsync();

        var sourceSums = await dbContext.Transactions
            .Where(t => t.SourceAccount!.CompanyEntityId == entityId && t.TransactionTime < beforeTime)
            .GroupBy(t => t.SourceAccountId)
            .Select(g => new { AccountId = g.Key, Sum = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Sum);

        var destinationSums = await dbContext.Transactions
            .Where(t => t.DestinationAccount!.CompanyEntityId == entityId && t.TransactionTime < beforeTime)
            .GroupBy(t => t.DestinationAccountId)
            .Select(g => new { AccountId = g.Key, Sum = g.Sum(t => t.Amount * t.ExchangeRate) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Sum);

        return allActiveAccounts.Select(a => new AccountWithBalance
        {
            Account = a,
            Balance = a.AccountType switch
            {
                FinanceAccountType.Asset or FinanceAccountType.Expense =>
                    destinationSums.GetValueOrDefault(a.Id) - sourceSums.GetValueOrDefault(a.Id),
                FinanceAccountType.Liability or FinanceAccountType.Equity or FinanceAccountType.Income =>
                    sourceSums.GetValueOrDefault(a.Id) - destinationSums.GetValueOrDefault(a.Id),
                _ => 0
            }
        }).ToList();
    }

    /// <summary>
    /// Calculates the balance for ALL accounts (including archived) of the given entity.
    /// Used by the Accounts management page.
    /// </summary>
    public async Task<List<AccountWithBalance>> GetAllAccountBalancesAsync(int entityId)
    {
        var accounts = await dbContext.FinanceAccounts
            .Where(a => a.CompanyEntityId == entityId)
            .OrderBy(a => a.AccountType)
            .ThenBy(a => a.AccountName)
            .ToListAsync();

        var sourceSums = await dbContext.Transactions
            .Where(t => t.SourceAccount!.CompanyEntityId == entityId)
            .GroupBy(t => t.SourceAccountId)
            .Select(g => new { AccountId = g.Key, Sum = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Sum);

        var destinationSums = await dbContext.Transactions
            .Where(t => t.DestinationAccount!.CompanyEntityId == entityId)
            .GroupBy(t => t.DestinationAccountId)
            .Select(g => new { AccountId = g.Key, Sum = g.Sum(t => t.Amount * t.ExchangeRate) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Sum);

        return accounts.Select(a => new AccountWithBalance
        {
            Account = a,
            Balance = a.AccountType switch
            {
                FinanceAccountType.Asset or FinanceAccountType.Expense =>
                    destinationSums.GetValueOrDefault(a.Id) - sourceSums.GetValueOrDefault(a.Id),
                FinanceAccountType.Liability or FinanceAccountType.Equity or FinanceAccountType.Income =>
                    sourceSums.GetValueOrDefault(a.Id) - destinationSums.GetValueOrDefault(a.Id),
                _ => 0
            }
        }).ToList();
    }

    /// <summary>
    /// Computes the trial balance (Opening, Period Inflow, Period Outflow, Closing) for every account
    /// of the given entity over [<paramref name="startTime"/>, <paramref name="endTime"/>),
    /// in both original currency and converted to base currency via <paramref name="rates"/>.
    /// </summary>
    public async Task<List<TrialBalanceRow>> GetTrialBalanceAsync(
        int entityId,
        DateTime startTime,
        DateTime endTime,
        Dictionary<string, decimal> rates,
        bool includeArchived = true)
    {
        var accountsQuery = dbContext.FinanceAccounts
            .AsNoTracking()
            .Where(a => a.CompanyEntityId == entityId);

        if (!includeArchived)
        {
            accountsQuery = accountsQuery.Where(a => !a.IsArchived);
        }

        var accounts = await accountsQuery
            .OrderBy(a => a.AccountType)
            .ThenBy(a => a.AccountName)
            .ToListAsync();

        // Pomelo-MySQL-safe separate source and destination aggregations
        var openingSourceSums = await dbContext.Transactions
            .Where(t => t.SourceAccount!.CompanyEntityId == entityId && t.TransactionTime < startTime)
            .GroupBy(t => t.SourceAccountId)
            .Select(g => new { AccountId = g.Key, Sum = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Sum);

        var openingDestSums = await dbContext.Transactions
            .Where(t => t.DestinationAccount!.CompanyEntityId == entityId && t.TransactionTime < startTime)
            .GroupBy(t => t.DestinationAccountId)
            .Select(g => new { AccountId = g.Key, Sum = g.Sum(t => t.Amount * t.ExchangeRate) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Sum);

        var periodSourceSums = await dbContext.Transactions
            .Where(t => t.SourceAccount!.CompanyEntityId == entityId &&
                        t.TransactionTime >= startTime && t.TransactionTime < endTime)
            .GroupBy(t => t.SourceAccountId)
            .Select(g => new { AccountId = g.Key, Sum = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Sum);

        var periodDestSums = await dbContext.Transactions
            .Where(t => t.DestinationAccount!.CompanyEntityId == entityId &&
                        t.TransactionTime >= startTime && t.TransactionTime < endTime)
            .GroupBy(t => t.DestinationAccountId)
            .Select(g => new { AccountId = g.Key, Sum = g.Sum(t => t.Amount * t.ExchangeRate) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Sum);

        return accounts.Select(a =>
        {
            var openSource = openingSourceSums.GetValueOrDefault(a.Id);
            var openDest = openingDestSums.GetValueOrDefault(a.Id);
            var periodOutflow = periodSourceSums.GetValueOrDefault(a.Id);
            var periodInflow = periodDestSums.GetValueOrDefault(a.Id);

            var openingBalance = ComputeSignedBalance(a.AccountType, openSource, openDest);
            var closingBalance = ComputeSignedBalance(
                a.AccountType,
                openSource + periodOutflow,
                openDest + periodInflow);
            var rate = rates.GetValueOrDefault(a.Currency, 1m);

            return new TrialBalanceRow
            {
                Account = a,
                ExchangeRateToBase = rate,
                OpeningBalance = openingBalance,
                PeriodInflow = periodInflow,
                PeriodOutflow = periodOutflow,
                PeriodNetChange = closingBalance - openingBalance,
                ClosingBalance = closingBalance,
                OpeningBalanceInBase = openingBalance * rate,
                PeriodInflowInBase = periodInflow * rate,
                PeriodOutflowInBase = periodOutflow * rate,
                ClosingBalanceInBase = closingBalance * rate,
            };
        }).ToList();
    }

    private static decimal ComputeSignedBalance(FinanceAccountType accountType, decimal sourceOutflow, decimal destinationInflow) =>
        accountType switch
        {
            FinanceAccountType.Asset or FinanceAccountType.Expense => destinationInflow - sourceOutflow,
            FinanceAccountType.Liability or FinanceAccountType.Equity or FinanceAccountType.Income => sourceOutflow - destinationInflow,
            _ => 0
        };

    /// <summary>
    /// Computes the total Assets, Liabilities, and Equity values converted to base currency.
    /// </summary>
    public static FinancialSnapshot GetFinancialSnapshot(
        List<AccountWithBalance> accountsWithBalance,
        Dictionary<string, decimal> rates)
    {
        return new FinancialSnapshot
        {
            TotalAssets = accountsWithBalance
                .Where(a => a.Account.AccountType == FinanceAccountType.Asset)
                .Sum(a => a.Balance * rates.GetValueOrDefault(a.Account.Currency, 1)),
            TotalLiabilities = accountsWithBalance
                .Where(a => a.Account.AccountType == FinanceAccountType.Liability)
                .Sum(a => a.Balance * rates.GetValueOrDefault(a.Account.Currency, 1)),
            TotalEquity = accountsWithBalance
                .Where(a => a.Account.AccountType == FinanceAccountType.Equity)
                .Sum(a => a.Balance * rates.GetValueOrDefault(a.Account.Currency, 1)),
        };
    }
}

public class FinancialSnapshot
{
    public decimal TotalAssets { get; init; }
    public decimal TotalLiabilities { get; init; }
    public decimal TotalEquity { get; init; }
}

public class TrialBalanceRow
{
    public required FinanceAccount Account { get; init; }
    public decimal ExchangeRateToBase { get; init; } = 1;
    public decimal OpeningBalance { get; init; }
    public decimal PeriodInflow { get; init; }
    public decimal PeriodOutflow { get; init; }
    public decimal PeriodNetChange { get; init; }
    public decimal ClosingBalance { get; init; }
    public decimal OpeningBalanceInBase { get; init; }
    public decimal PeriodInflowInBase { get; init; }
    public decimal PeriodOutflowInBase { get; init; }
    public decimal ClosingBalanceInBase { get; init; }
}
