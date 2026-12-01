using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/ledger")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageLedger)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class LedgerApiController(
    EmployeeCenterDbContext dbContext,
    StorageService storageService,
    LedgerBalanceService balanceService,
    LedgerExchangeRateService exchangeRateService,
    LedgerStatisticsService statisticsService) : ControllerBase
{
    [HttpGet("entities")]
    public async Task<IActionResult> ListEntities()
    {
        var entities = await dbContext.CompanyEntities
            .AsNoTracking()
            .Where(e => e.CreateLedger)
            .OrderBy(e => e.CompanyName)
            .ToListAsync();

        return this.Protocol(new ListLedgerEntitiesResponse
        {
            Code = Code.ResultShown,
            Message = "Ledger entities retrieved.",
            Entities = entities.Select(e => new LedgerEntityDto
            {
                Id = e.Id,
                CompanyName = e.CompanyName,
                CompanyNameEnglish = e.CompanyNameEnglish,
                EntityCode = e.EntityCode,
                BaseCurrency = e.BaseCurrency
            }).ToList()
        });
    }

    [HttpGet("entities/{entityId:int}/accounts")]
    public async Task<IActionResult> ListAccounts(int entityId, [FromQuery] bool includeArchived = true)
    {
        var entity = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == entityId);
        if (entity == null || !entity.CreateLedger)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Ledger-enabled company entity #{entityId} was not found."
            });
        }

        var accounts = await balanceService.GetAllAccountBalancesAsync(entityId);
        if (!includeArchived)
        {
            accounts = accounts.Where(a => !a.Account.IsArchived).ToList();
        }

        return this.Protocol(new ListLedgerAccountsResponse
        {
            Code = Code.ResultShown,
            Message = "Ledger accounts retrieved.",
            EntityId = entity.Id,
            EntityName = entity.CompanyName,
            BaseCurrency = entity.BaseCurrency,
            Accounts = accounts.Select(a => ToAccountDto(a.Account, a.Balance)).ToList()
        });
    }

    [HttpPost("entities/{entityId:int}/accounts")]
    public async Task<IActionResult> CreateAccount(int entityId, [FromBody] SaveLedgerAccountRequest request)
    {
        var entity = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == entityId);
        if (entity == null || !entity.CreateLedger)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Ledger-enabled company entity #{entityId} was not found."
            });
        }

        if (!Enum.TryParse<FinanceAccountType>(request.AccountType.Trim(), ignoreCase: true, out var accountType))
        {
            var valid = string.Join(", ", Enum.GetNames<FinanceAccountType>());
            return this.InvalidInput($"Invalid AccountType '{request.AccountType}'. Valid values: {valid}.");
        }

        var account = new FinanceAccount
        {
            AccountName = request.AccountName.Trim(),
            AccountType = accountType,
            CompanyEntityId = entityId,
            Currency = request.Currency.Trim(),
            ShowInDashboard = request.ShowInDashboard,
            IsArchived = false
        };

        dbContext.FinanceAccounts.Add(account);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new LedgerAccountResponse
        {
            Code = Code.JobDone,
            Message = $"Finance account #{account.Id} created.",
            Account = ToAccountDto(account, balance: 0)
        });
    }

    [HttpPut("accounts/{accountId:int}")]
    public async Task<IActionResult> UpdateAccount(int accountId, [FromBody] SaveLedgerAccountRequest request)
    {
        var account = await dbContext.FinanceAccounts.FindAsync(accountId);
        if (account == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Finance account #{accountId} was not found."
            });
        }

        if (!Enum.TryParse<FinanceAccountType>(request.AccountType.Trim(), ignoreCase: true, out var accountType))
        {
            var valid = string.Join(", ", Enum.GetNames<FinanceAccountType>());
            return this.InvalidInput($"Invalid AccountType '{request.AccountType}'. Valid values: {valid}.");
        }

        account.AccountName = request.AccountName.Trim();
        account.AccountType = accountType;
        account.Currency = request.Currency.Trim();
        account.ShowInDashboard = request.ShowInDashboard;
        account.IsArchived = request.IsArchived;
        await dbContext.SaveChangesAsync();

        var balances = await balanceService.GetAllAccountBalancesAsync(account.CompanyEntityId);
        var balance = balances.FirstOrDefault(b => b.Account.Id == account.Id)?.Balance ?? 0;

        return this.Protocol(new LedgerAccountResponse
        {
            Code = Code.JobDone,
            Message = $"Finance account #{account.Id} updated.",
            Account = ToAccountDto(account, balance)
        });
    }

    [HttpGet("entities/{entityId:int}/transactions")]
    public async Task<IActionResult> ListTransactions(
        int entityId,
        [FromQuery] int? accountId,
        [FromQuery] int? year,
        [FromQuery] int? month,
        [FromQuery] int take = 100)
    {
        var entity = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == entityId);
        if (entity == null || !entity.CreateLedger)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Ledger-enabled company entity #{entityId} was not found."
            });
        }

        if (month.HasValue && (month.Value < 1 || month.Value > 12))
        {
            return this.InvalidInput("Month must be between 1 and 12.");
        }

        var clampedTake = Math.Clamp(take, 1, 500);
        var query = dbContext.Transactions
            .AsNoTracking()
            .Include(t => t.SourceAccount)
            .Include(t => t.DestinationAccount)
            .Where(t => t.SourceAccount!.CompanyEntityId == entityId || t.DestinationAccount!.CompanyEntityId == entityId);

        if (accountId.HasValue)
        {
            query = query.Where(t => t.SourceAccountId == accountId.Value || t.DestinationAccountId == accountId.Value);
        }

        if (year.HasValue)
        {
            var (startTime, endTime) = GetPeriodRange(year.Value, month);
            query = query.Where(t => t.TransactionTime >= startTime && t.TransactionTime < endTime);
        }

        var transactions = await query
            .OrderByDescending(t => t.TransactionTime)
            .ThenByDescending(t => t.Id)
            .Take(clampedTake)
            .ToListAsync();

        return this.Protocol(new ListLedgerTransactionsResponse
        {
            Code = Code.ResultShown,
            Message = "Ledger transactions retrieved.",
            EntityId = entity.Id,
            EntityName = entity.CompanyName,
            Transactions = transactions.Select(t => ToTransactionDto(t, entityId)).ToList()
        });
    }

    [HttpGet("transactions/{transactionId:int}")]
    public async Task<IActionResult> GetTransaction(int transactionId)
    {
        var transaction = await dbContext.Transactions
            .AsNoTracking()
            .Include(t => t.SourceAccount)
            .Include(t => t.DestinationAccount)
            .FirstOrDefaultAsync(t => t.Id == transactionId);

        if (transaction == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Transaction #{transactionId} was not found."
            });
        }

        var entityId = transaction.SourceAccount?.CompanyEntityId ?? transaction.DestinationAccount?.CompanyEntityId ?? 0;
        return this.Protocol(new LedgerTransactionResponse
        {
            Code = Code.ResultShown,
            Message = "Transaction retrieved.",
            Transaction = ToTransactionDto(transaction, entityId)
        });
    }

    [HttpPost("entities/{entityId:int}/transactions")]
    public async Task<IActionResult> CreateTransaction(int entityId, [FromBody] SaveLedgerTransactionRequest request)
    {
        var entity = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == entityId);
        if (entity == null || !entity.CreateLedger)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Ledger-enabled company entity #{entityId} was not found."
            });
        }

        if (request.SourceAccountId == request.DestinationAccountId)
        {
            return this.InvalidInput("SourceAccountId and DestinationAccountId cannot be the same account.");
        }

        var attachmentError = ValidateTransactionAttachments(request);
        if (attachmentError != null)
        {
            return this.InvalidInput(attachmentError);
        }

        var sourceAccount = await dbContext.FinanceAccounts.FindAsync(request.SourceAccountId);
        var destinationAccount = await dbContext.FinanceAccounts.FindAsync(request.DestinationAccountId);
        if (sourceAccount == null || destinationAccount == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Source or destination finance account was not found."
            });
        }

        if (sourceAccount.CompanyEntityId != entityId && destinationAccount.CompanyEntityId != entityId)
        {
            return this.InvalidInput("At least one of the accounts must belong to the specified company entity.");
        }

        var transaction = new Transaction
        {
            Description = request.Description.Trim(),
            Notes = TrimOrNull(request.Notes),
            SourceAccountId = request.SourceAccountId,
            DestinationAccountId = request.DestinationAccountId,
            Amount = request.Amount,
            ExchangeRate = request.ExchangeRate,
            InvoicePath = TrimOrNull(request.InvoicePath),
            MT103Path = TrimOrNull(request.MT103Path),
            PaymentVoucherPath = TrimOrNull(request.PaymentVoucherPath),
            TransactionTime = request.TransactionTime ?? DateTime.UtcNow
        };

        dbContext.Transactions.Add(transaction);
        await dbContext.SaveChangesAsync();

        transaction.SourceAccount = sourceAccount;
        transaction.DestinationAccount = destinationAccount;

        return this.Protocol(new LedgerTransactionResponse
        {
            Code = Code.JobDone,
            Message = $"Transaction #{transaction.Id} created.",
            Transaction = ToTransactionDto(transaction, entityId)
        });
    }

    [HttpPut("transactions/{transactionId:int}")]
    public async Task<IActionResult> UpdateTransaction(int transactionId, [FromBody] SaveLedgerTransactionRequest request)
    {
        if (request.SourceAccountId == request.DestinationAccountId)
        {
            return this.InvalidInput("SourceAccountId and DestinationAccountId cannot be the same account.");
        }

        var attachmentError = ValidateTransactionAttachments(request);
        if (attachmentError != null)
        {
            return this.InvalidInput(attachmentError);
        }

        var transaction = await dbContext.Transactions.FindAsync(transactionId);
        if (transaction == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Transaction #{transactionId} was not found."
            });
        }

        var sourceAccount = await dbContext.FinanceAccounts.FindAsync(request.SourceAccountId);
        var destinationAccount = await dbContext.FinanceAccounts.FindAsync(request.DestinationAccountId);
        if (sourceAccount == null || destinationAccount == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = "Source or destination finance account was not found."
            });
        }

        var newInvoicePath = TrimOrNull(request.InvoicePath);
        var newMt103Path = TrimOrNull(request.MT103Path);
        var newVoucherPath = TrimOrNull(request.PaymentVoucherPath);

        // Mirror LedgerController.EditTransaction: changing an attachment invalidates stale OCR results and resets retry budgets.
        var changedAttachmentTypes = new[]
        {
            (Old: transaction.InvoicePath, New: newInvoicePath, Type: TransactionAttachmentType.Invoice),
            (Old: transaction.MT103Path, New: newMt103Path, Type: TransactionAttachmentType.MT103),
            (Old: transaction.PaymentVoucherPath, New: newVoucherPath, Type: TransactionAttachmentType.PaymentVoucher)
        }.Where(a => a.Old != a.New).Select(a => a.Type).ToArray();

        if (changedAttachmentTypes.Length > 0)
        {
            var staleResults = await dbContext.TransactionOcrResults
                .Where(r => r.TransactionId == transaction.Id && changedAttachmentTypes.Contains(r.AttachmentType))
                .ToListAsync();
            dbContext.TransactionOcrResults.RemoveRange(staleResults);
            transaction.OcrAttemptCount = 0;
            transaction.EmptyResultCount = 0;
            transaction.LastOcrAttemptTime = null;
        }

        transaction.Description = request.Description.Trim();
        transaction.Notes = TrimOrNull(request.Notes);
        transaction.SourceAccountId = request.SourceAccountId;
        transaction.DestinationAccountId = request.DestinationAccountId;
        transaction.Amount = request.Amount;
        transaction.ExchangeRate = request.ExchangeRate;
        transaction.InvoicePath = newInvoicePath;
        transaction.MT103Path = newMt103Path;
        transaction.PaymentVoucherPath = newVoucherPath;
        if (request.TransactionTime.HasValue)
        {
            transaction.TransactionTime = request.TransactionTime.Value;
        }

        await dbContext.SaveChangesAsync();

        transaction.SourceAccount = sourceAccount;
        transaction.DestinationAccount = destinationAccount;

        return this.Protocol(new LedgerTransactionResponse
        {
            Code = Code.JobDone,
            Message = $"Transaction #{transaction.Id} updated.",
            Transaction = ToTransactionDto(transaction, sourceAccount.CompanyEntityId)
        });
    }

    [HttpDelete("transactions/{transactionId:int}")]
    public async Task<IActionResult> DeleteTransaction(int transactionId)
    {
        var transaction = await dbContext.Transactions.FindAsync(transactionId);
        if (transaction == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Transaction #{transactionId} was not found."
            });
        }

        dbContext.Transactions.Remove(transaction);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new AiurResponse
        {
            Code = Code.JobDone,
            Message = $"Transaction #{transactionId} deleted."
        });
    }

    [HttpGet("transactions/{transactionId:int}/ocr")]
    public async Task<IActionResult> GetTransactionOcr(int transactionId)
    {
        var transaction = await dbContext.Transactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == transactionId);
        if (transaction == null)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Transaction #{transactionId} was not found."
            });
        }

        var results = await dbContext.TransactionOcrResults
            .AsNoTracking()
            .Where(r => r.TransactionId == transactionId)
            .OrderBy(r => r.AttachmentType)
            .ToListAsync();

        return this.Protocol(new TransactionOcrResultsResponse
        {
            Code = Code.ResultShown,
            Message = "Transaction OCR results retrieved.",
            TransactionId = transaction.Id,
            OcrAttemptCount = transaction.OcrAttemptCount,
            EmptyResultCount = transaction.EmptyResultCount,
            LastOcrAttemptTime = transaction.LastOcrAttemptTime,
            Results = results.Select(r => new TransactionOcrResultDto
            {
                Id = r.Id,
                TransactionId = r.TransactionId,
                AttachmentType = r.AttachmentType.ToString(),
                JsonResult = r.JsonResult,
                PlainText = r.PlainText,
                CreateTime = r.CreateTime
            }).ToList()
        });
    }

    [HttpGet("entities/{entityId:int}/summary")]
    public async Task<IActionResult> GetSummary(int entityId, [FromQuery] int? accountId, [FromQuery] int? year, [FromQuery] int? month)
    {
        var entity = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == entityId);
        if (entity == null || !entity.CreateLedger)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Ledger-enabled company entity #{entityId} was not found."
            });
        }

        if (month.HasValue && (month.Value < 1 || month.Value > 12))
        {
            return this.InvalidInput("Month must be between 1 and 12.");
        }

        var resolvedYear = year ?? DateTime.UtcNow.Year;
        var (startTime, endTime) = GetPeriodRange(resolvedYear, month);

        var accountsWithBalance = await balanceService.GetAccountBalancesAsync(entityId, endTime);
        var rates = await exchangeRateService.GetLatestExchangeRatesAsync(entityId, entity.BaseCurrency);
        var snapshot = LedgerBalanceService.GetFinancialSnapshot(accountsWithBalance, rates);
        var flow = await statisticsService.GetFlowSummaryAsync(entityId, accountId, startTime, endTime, rates);
        var burnRate = await statisticsService.GetBurnRateAsync(entityId, rates);

        decimal totalAssetsToRun;
        if (accountId.HasValue)
        {
            var account = accountsWithBalance.FirstOrDefault(a => a.Account.Id == accountId.Value);
            totalAssetsToRun = account != null && account.Account.AccountType == FinanceAccountType.Asset
                ? account.Balance
                : 0;
        }
        else
        {
            totalAssetsToRun = snapshot.TotalAssets;
        }

        return this.Protocol(new LedgerSummaryResponse
        {
            Code = Code.ResultShown,
            Message = "Ledger summary retrieved.",
            EntityId = entity.Id,
            EntityName = entity.CompanyName,
            BaseCurrency = entity.BaseCurrency,
            Year = resolvedYear,
            Month = month,
            AccountId = accountId,
            Accounts = accountsWithBalance
                .Where(a => a.Account.ShowInDashboard)
                .Select(a => ToAccountDto(a.Account, a.Balance))
                .ToList(),
            FilteredAccountBalance = accountId.HasValue
                ? accountsWithBalance.FirstOrDefault(a => a.Account.Id == accountId)?.Balance ?? 0
                : 0,
            TotalAssets = snapshot.TotalAssets,
            TotalLiabilities = snapshot.TotalLiabilities,
            TotalEquity = snapshot.TotalEquity,
            TotalInflow = flow.TotalInflow,
            TotalOutflow = flow.TotalOutflow,
            RevenueForPeriod = flow.TotalInflow,
            ExpensesForPeriod = flow.TotalOutflow,
            NetIncomeForPeriod = flow.TotalInflow - flow.TotalOutflow,
            MonthlyBurnRate = burnRate,
            RunwayMonths = LedgerStatisticsService.CalculateRunway(totalAssetsToRun, burnRate)
        });
    }

    [HttpGet("entities/{entityId:int}/chart")]
    public async Task<IActionResult> GetChart(int entityId, [FromQuery] int? accountId, [FromQuery] int? year)
    {
        var entity = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == entityId);
        if (entity == null || !entity.CreateLedger)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Ledger-enabled company entity #{entityId} was not found."
            });
        }

        var resolvedYear = year ?? DateTime.UtcNow.Year;
        var rates = await exchangeRateService.GetLatestExchangeRatesAsync(entityId, entity.BaseCurrency);
        var chart = await statisticsService.GetMonthlyChartDataAsync(entityId, accountId, resolvedYear, rates);

        return this.Protocol(new LedgerChartResponse
        {
            Code = Code.ResultShown,
            Message = "Ledger monthly chart retrieved.",
            EntityId = entity.Id,
            Year = resolvedYear,
            AccountId = accountId,
            Labels = chart.Labels.ToList(),
            InflowData = chart.InflowData.ToList(),
            OutflowData = chart.OutflowData.ToList()
        });
    }

    [HttpGet("entities/{entityId:int}/asset-trend")]
    public async Task<IActionResult> GetAssetTrend(int entityId, [FromQuery] int? accountId, [FromQuery] int? year)
    {
        var entity = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == entityId);
        if (entity == null || !entity.CreateLedger)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Ledger-enabled company entity #{entityId} was not found."
            });
        }

        if (accountId.HasValue)
        {
            var account = await dbContext.FinanceAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId.Value);
            if (account == null || account.CompanyEntityId != entityId || account.IsArchived ||
                account.AccountType != FinanceAccountType.Asset || account.Currency != entity.BaseCurrency)
            {
                return this.InvalidInput($"Account #{accountId.Value} must be an active Asset account in {entity.BaseCurrency} belonging to entity #{entityId}.");
            }
        }

        var resolvedYear = year ?? DateTime.UtcNow.Year;
        var rates = await exchangeRateService.GetLatestExchangeRatesAsync(entityId, entity.BaseCurrency);
        var trend = await statisticsService.GetMonthlyAssetTrendAsync(entityId, resolvedYear, rates, accountId);

        return this.Protocol(new LedgerAssetTrendResponse
        {
            Code = Code.ResultShown,
            Message = "Ledger asset trend retrieved.",
            EntityId = entity.Id,
            Year = resolvedYear,
            AccountId = accountId,
            Labels = trend.Labels.ToList(),
            AssetData = trend.AssetData.ToList(),
            LiabilityData = trend.LiabilityData.ToList(),
            NetData = trend.AssetData.Zip(trend.LiabilityData, (asset, liability) => asset - liability).ToList()
        });
    }

    [HttpGet("entities/{entityId:int}/distribution")]
    public async Task<IActionResult> GetDistribution(int entityId, [FromQuery] int accountId, [FromQuery] int? year, [FromQuery] int? month)
    {
        var entity = await dbContext.CompanyEntities.AsNoTracking().FirstOrDefaultAsync(e => e.Id == entityId);
        if (entity == null || !entity.CreateLedger)
        {
            return this.Protocol(new AiurResponse
            {
                Code = Code.NotFound,
                Message = $"Ledger-enabled company entity #{entityId} was not found."
            });
        }

        if (month.HasValue && (month.Value < 1 || month.Value > 12))
        {
            return this.InvalidInput("Month must be between 1 and 12.");
        }

        var resolvedYear = year ?? DateTime.UtcNow.Year;
        var (startTime, endTime) = GetPeriodRange(resolvedYear, month);
        var distribution = await statisticsService.GetFlowDistributionAsync(entityId, accountId, startTime, endTime);

        return this.Protocol(new LedgerDistributionResponse
        {
            Code = Code.ResultShown,
            Message = "Ledger flow distribution retrieved.",
            EntityId = entity.Id,
            AccountId = accountId,
            Year = resolvedYear,
            Month = month,
            InflowDistribution = distribution.InflowDistribution
                .OrderByDescending(kv => kv.Value)
                .Select(kv => new LedgerDistributionItemDto { AccountName = kv.Key, Amount = kv.Value })
                .ToList(),
            OutflowDistribution = distribution.OutflowDistribution
                .OrderByDescending(kv => kv.Value)
                .Select(kv => new LedgerDistributionItemDto { AccountName = kv.Key, Amount = kv.Value })
                .ToList()
        });
    }

    private string? ValidateTransactionAttachments(SaveLedgerTransactionRequest request)
    {
        var checks = new[]
        {
            (Path: TrimOrNull(request.InvoicePath), Prefix: "ledger-invoices/", Purpose: "ledger-invoice", Field: nameof(request.InvoicePath)),
            (Path: TrimOrNull(request.MT103Path), Prefix: "ledger-mt103/", Purpose: "ledger-mt103", Field: nameof(request.MT103Path)),
            (Path: TrimOrNull(request.PaymentVoucherPath), Prefix: "ledger-vouchers/", Purpose: "ledger-voucher", Field: nameof(request.PaymentVoucherPath))
        };

        foreach (var check in checks)
        {
            if (check.Path == null) continue;
            if (!check.Path.StartsWith(check.Prefix, StringComparison.Ordinal))
            {
                return $"{check.Field} must start with '{check.Prefix}'. Upload first using purpose '{check.Purpose}'.";
            }

            try
            {
                var physicalPath = storageService.GetFilePhysicalPath(check.Path, isVault: true);
                if (!System.IO.File.Exists(physicalPath))
                {
                    return $"{check.Field} does not exist on the server. Please upload the file first.";
                }
            }
            catch (ArgumentException)
            {
                return $"{check.Field} is not a valid storage path.";
            }
        }

        return null;
    }

    private static (DateTime StartTime, DateTime EndTime) GetPeriodRange(int year, int? month)
    {
        if (month.HasValue)
        {
            var start = new DateTime(year, month.Value, 1, 0, 0, 0, DateTimeKind.Utc);
            return (start, start.AddMonths(1));
        }

        var yearStart = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return (yearStart, yearStart.AddYears(1));
    }

    private static LedgerAccountDto ToAccountDto(FinanceAccount account, decimal balance) => new()
    {
        Id = account.Id,
        EntityId = account.CompanyEntityId,
        AccountName = account.AccountName,
        AccountType = account.AccountType.ToString(),
        Currency = account.Currency,
        IsArchived = account.IsArchived,
        ShowInDashboard = account.ShowInDashboard,
        Balance = balance,
        CreationTime = account.CreationTime
    };

    private LedgerTransactionDto ToTransactionDto(Transaction transaction, int entityId) => new()
    {
        Id = transaction.Id,
        EntityId = entityId,
        Description = transaction.Description,
        Notes = transaction.Notes,
        SourceAccountId = transaction.SourceAccountId,
        SourceAccountName = transaction.SourceAccount?.AccountName,
        SourceCurrency = transaction.SourceAccount?.Currency,
        DestinationAccountId = transaction.DestinationAccountId,
        DestinationAccountName = transaction.DestinationAccount?.AccountName,
        DestinationCurrency = transaction.DestinationAccount?.Currency,
        Amount = transaction.Amount,
        ExchangeRate = transaction.ExchangeRate,
        ConvertedAmount = transaction.Amount * transaction.ExchangeRate,
        InvoicePath = transaction.InvoicePath,
        InvoiceUrl = string.IsNullOrWhiteSpace(transaction.InvoicePath) ? null : storageService.RelativePathToInternetUrl(transaction.InvoicePath, isVault: true),
        MT103Path = transaction.MT103Path,
        MT103Url = string.IsNullOrWhiteSpace(transaction.MT103Path) ? null : storageService.RelativePathToInternetUrl(transaction.MT103Path, isVault: true),
        PaymentVoucherPath = transaction.PaymentVoucherPath,
        PaymentVoucherUrl = string.IsNullOrWhiteSpace(transaction.PaymentVoucherPath) ? null : storageService.RelativePathToInternetUrl(transaction.PaymentVoucherPath, isVault: true),
        TransactionTime = transaction.TransactionTime,
        CreateTime = transaction.CreateTime,
        OcrAttemptCount = transaction.OcrAttemptCount,
        EmptyResultCount = transaction.EmptyResultCount,
        LastOcrAttemptTime = transaction.LastOcrAttemptTime
    };

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
