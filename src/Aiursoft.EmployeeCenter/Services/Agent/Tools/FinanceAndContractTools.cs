using Aiursoft.AgentKit;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Services.Agent.Tools;

public sealed class ListFinanceAccountsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext,
    LedgerBalanceService ledgerBalanceService) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "list_finance_accounts";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "List company finance ledger accounts and their current calculated balances. Requires CanManageLedger permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["companyEntityId"] = IntegerParam("Optional company entity ID to filter accounts."),
            ["includeArchived"] = BooleanParam("Whether to include archived accounts (default false).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanManageLedger);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var companyEntityId = ReadInt(arguments, "companyEntityId");
        var includeArchived = ReadBool(arguments, "includeArchived") ?? false;

        var entitiesQuery = dbContext.CompanyEntities.AsNoTracking();
        if (companyEntityId.HasValue)
        {
            entitiesQuery = entitiesQuery.Where(e => e.Id == companyEntityId.Value);
        }
        else
        {
            entitiesQuery = entitiesQuery.Where(e => e.CreateLedger);
        }

        var entities = await entitiesQuery
            .OrderBy(e => e.CompanyName)
            .Take(20)
            .Select(e => new { e.Id, e.CompanyName, e.BaseCurrency })
            .ToListAsync(cancellationToken);

        var result = new List<object>();
        foreach (var entity in entities)
        {
            var balances = await ledgerBalanceService.GetAllAccountBalancesAsync(entity.Id);
            var filtered = includeArchived
                ? balances
                : balances.Where(b => !b.Account.IsArchived).ToList();

            result.Add(new
            {
                CompanyEntityId = entity.Id,
                entity.CompanyName,
                entity.BaseCurrency,
                Accounts = filtered.Select(b => new
                {
                    b.Account.Id,
                    b.Account.AccountName,
                    AccountType = b.Account.AccountType.ToString(),
                    b.Account.Currency,
                    b.Account.IsArchived,
                    b.Balance
                }).ToList()
            });
        }

        return JToken.FromObject(new
        {
            EntityCount = result.Count,
            Entities = result
        });
    }
}

public sealed class SearchTransactionsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_transactions";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search financial ledger transactions across company entities with optional keyword, entity, account, and date filters. Requires CanManageLedger permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["keyword"] = StringParam("Optional keyword matching transaction description, notes, or OCR text."),
            ["companyEntityId"] = IntegerParam("Optional company entity ID."),
            ["accountId"] = IntegerParam("Optional source or destination account ID."),
            ["fromDate"] = StringParam("Optional inclusive start date (YYYY-MM-DD)."),
            ["toDate"] = StringParam("Optional inclusive end date (YYYY-MM-DD)."),
            ["page"] = IntegerParam("Page number starting at 1 (default 1)."),
            ["limit"] = IntegerParam("Items per page (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanManageLedger);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var keyword = ReadString(arguments, "keyword");
        var companyEntityId = ReadInt(arguments, "companyEntityId");
        var accountId = ReadInt(arguments, "accountId");
        var fromDate = ReadUtcDate(arguments, "fromDate");
        var toDate = ReadUtcDate(arguments, "toDate");
        var page = ReadPage(arguments);
        var limit = ReadLimit(arguments, 20, 50);

        var query = dbContext.Transactions.AsNoTracking();

        if (companyEntityId.HasValue)
        {
            query = query.Where(t =>
                (t.SourceAccount != null && t.SourceAccount.CompanyEntityId == companyEntityId.Value) ||
                (t.DestinationAccount != null && t.DestinationAccount.CompanyEntityId == companyEntityId.Value));
        }

        if (accountId.HasValue)
        {
            query = query.Where(t => t.SourceAccountId == accountId.Value || t.DestinationAccountId == accountId.Value);
        }

        if (fromDate.HasValue)
        {
            query = query.Where(t => t.TransactionTime >= fromDate.Value);
        }

        if (toDate.HasValue && toDate.Value.Date < DateTime.MaxValue.Date)
        {
            var endExclusive = toDate.Value.Date.AddDays(1);
            query = query.Where(t => t.TransactionTime < endExclusive);
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var matchingTxIdsFromOcr = dbContext.TransactionOcrResults
                .AsNoTracking()
                .Where(o => o.PlainText != null && o.PlainText.Contains(keyword))
                .Select(o => o.TransactionId);

            query = query.Where(t =>
                t.Description.Contains(keyword) ||
                (t.Notes != null && t.Notes.Contains(keyword)) ||
                matchingTxIdsFromOcr.Contains(t.Id));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(t => t.TransactionTime)
            .Skip((page - 1) * limit)
            .Take(limit)
            .Select(t => new
            {
                t.Id,
                TransactionTimeUtc = t.TransactionTime.ToString("yyyy-MM-dd"),
                t.Description,
                Notes = t.Notes,
                t.Amount,
                t.ExchangeRate,
                SourceAccountId = t.SourceAccountId,
                SourceAccount = t.SourceAccount != null ? t.SourceAccount.AccountName : null,
                SourceCurrency = t.SourceAccount != null ? t.SourceAccount.Currency : null,
                DestinationAccountId = t.DestinationAccountId,
                DestinationAccount = t.DestinationAccount != null ? t.DestinationAccount.AccountName : null,
                DestinationCurrency = t.DestinationAccount != null ? t.DestinationAccount.Currency : null,
                CompanyEntity = t.SourceAccount != null && t.SourceAccount.CompanyEntity != null
                    ? t.SourceAccount.CompanyEntity.CompanyName
                    : null,
                HasInvoice = !string.IsNullOrEmpty(t.InvoicePath),
                HasMt103 = !string.IsNullOrEmpty(t.MT103Path),
                HasPaymentVoucher = !string.IsNullOrEmpty(t.PaymentVoucherPath)
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            TotalCount = totalCount,
            Page = page,
            Limit = limit,
            Transactions = rows.Select(t => new
            {
                t.Id,
                t.TransactionTimeUtc,
                t.Description,
                Notes = Truncate(t.Notes, 400),
                t.Amount,
                t.ExchangeRate,
                t.SourceAccountId,
                t.SourceAccount,
                t.SourceCurrency,
                t.DestinationAccountId,
                t.DestinationAccount,
                t.DestinationCurrency,
                t.CompanyEntity,
                t.HasInvoice,
                t.HasMt103,
                t.HasPaymentVoucher
            })
        });
    }
}

public sealed class GetTransactionDetailAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "get_transaction_detail";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Get detailed information for a specific ledger transaction including its attachment OCR results. Requires CanManageLedger permission.",
        ObjectSchema(
            new Dictionary<string, JObject>
            {
                ["transactionId"] = IntegerParam("The transaction ID to inspect.")
            },
            required: ["transactionId"]));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanManageLedger);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var transactionId = ReadInt(arguments, "transactionId");
        if (!transactionId.HasValue)
        {
            return ErrorResult("transactionId is required.");
        }

        var transaction = await dbContext.Transactions
            .AsNoTracking()
            .Where(t => t.Id == transactionId.Value)
            .Select(t => new
            {
                t.Id,
                TransactionTimeUtc = t.TransactionTime.ToString("yyyy-MM-dd HH:mm"),
                t.Description,
                t.Notes,
                t.Amount,
                t.ExchangeRate,
                DestinationAmount = t.Amount * t.ExchangeRate,
                SourceAccount = t.SourceAccount != null ? new { t.SourceAccount.Id, t.SourceAccount.AccountName, t.SourceAccount.Currency } : null,
                DestinationAccount = t.DestinationAccount != null ? new { t.DestinationAccount.Id, t.DestinationAccount.AccountName, t.DestinationAccount.Currency } : null,
                CompanyEntity = t.SourceAccount != null && t.SourceAccount.CompanyEntity != null
                    ? t.SourceAccount.CompanyEntity.CompanyName
                    : null
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (transaction is null)
        {
            return ErrorResult($"Transaction #{transactionId.Value} was not found.");
        }

        var ocrResults = await dbContext.TransactionOcrResults
            .AsNoTracking()
            .Where(o => o.TransactionId == transactionId.Value)
            .OrderBy(o => o.AttachmentType)
            .Select(o => new
            {
                AttachmentType = o.AttachmentType.ToString(),
                o.PlainText,
                CreatedAtUtc = o.CreateTime.ToString("yyyy-MM-dd")
            })
            .ToListAsync(cancellationToken);

        return JToken.FromObject(new
        {
            Transaction = transaction,
            OcrResults = ocrResults.Select(o => new
            {
                o.AttachmentType,
                o.CreatedAtUtc,
                PlainText = Truncate(o.PlainText, 4000)
            })
        });
    }
}

public sealed class SearchContractsAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "search_contracts";

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Search company contracts and folders by name, status, or OCR plain text. Requires CanViewContractHistory permission.",
        ObjectSchema(new Dictionary<string, JObject>
        {
            ["query"] = StringParam("Optional keyword matching contract name, folder name, or OCR text."),
            ["status"] = StringParam("Optional status filter (e.g. Active, PendingSignature, Invalid, Archived)."),
            ["folderId"] = IntegerParam("Optional contract folder ID."),
            ["limit"] = IntegerParam("Maximum contracts to return (1-50, default 20).")
        }));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanViewContractHistory);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var queryText = ReadString(arguments, "query");
        var statusRaw = ReadString(arguments, "status");
        var folderId = ReadInt(arguments, "folderId");
        var limit = ReadLimit(arguments, 20, 50);

        var folders = await dbContext.ContractFolders
            .AsNoTracking()
            .OrderBy(f => f.Name)
            .Take(50)
            .Select(f => new { f.Id, f.Name, f.ParentFolderId })
            .ToListAsync(cancellationToken);

        var query = dbContext.Contracts.AsNoTracking();
        if (folderId.HasValue)
        {
            query = query.Where(c => c.FolderId == folderId.Value);
        }

        if (!string.IsNullOrWhiteSpace(statusRaw) &&
            Enum.TryParse<ContractStatus>(statusRaw, ignoreCase: true, out var status))
        {
            query = query.Where(c => c.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(queryText))
        {
            var ocrContractIds = dbContext.ContractOcrResults
                .AsNoTracking()
                .Where(o => o.PlainText != null && o.PlainText.Contains(queryText))
                .Select(o => o.ContractId);

            query = query.Where(c =>
                c.Name.Contains(queryText) ||
                (c.Folder != null && c.Folder.Name.Contains(queryText)) ||
                ocrContractIds.Contains(c.Id));
        }

        var contracts = await query
            .OrderByDescending(c => c.CreateTime)
            .Take(limit)
            .Select(c => new
            {
                c.Id,
                c.Name,
                Status = c.Status.ToString(),
                c.IsPublic,
                c.FolderId,
                FolderName = c.Folder != null ? c.Folder.Name : null,
                CreatedAtUtc = c.CreateTime.ToString("yyyy-MM-dd")
            })
            .ToListAsync(cancellationToken);

        var contractIds = contracts.Select(c => c.Id).ToArray();
        var ocrSnippets = await dbContext.ContractOcrResults
            .AsNoTracking()
            .Where(o => contractIds.Contains(o.ContractId))
            .Select(o => new { o.ContractId, o.PlainText })
            .ToDictionaryAsync(o => o.ContractId, o => o.PlainText, cancellationToken);

        return JToken.FromObject(new
        {
            Folders = folders,
            Count = contracts.Count,
            Contracts = contracts.Select(c => new
            {
                c.Id,
                c.Name,
                c.Status,
                c.IsPublic,
                c.FolderId,
                c.FolderName,
                c.CreatedAtUtc,
                HasOcr = ocrSnippets.TryGetValue(c.Id, out var text) && !string.IsNullOrWhiteSpace(text),
                Excerpt = ocrSnippets.TryGetValue(c.Id, out var snippetText) ? BuildSnippet(snippetText, queryText, 300) : null
            })
        });
    }
}

public sealed class ReadContractOcrAgentTool(
    EmployeeCenterAgentActor actor,
    EmployeeCenterDbContext dbContext) : EmployeeCenterAgentToolBase(actor)
{
    public const string ToolName = "read_contract_ocr";
    private const int ChunkSize = 6000;

    public override ToolDefinition Definition { get; } = new(
        ToolName,
        "Read the OCR extracted text of a specific contract by contractId, with optional character offset pagination. Requires CanViewContractHistory permission.",
        ObjectSchema(
            new Dictionary<string, JObject>
            {
                ["contractId"] = IntegerParam("The contract ID to read."),
                ["offset"] = IntegerParam("Optional starting character offset (default 0).")
            },
            required: ["contractId"]));

    protected override void EnsureAuthorized() => Actor.EnsurePermission(AppPermissionNames.CanViewContractHistory);

    protected override async Task<JToken> ExecuteAuthorizedAsync(JObject arguments, CancellationToken cancellationToken)
    {
        var contractId = ReadInt(arguments, "contractId");
        if (!contractId.HasValue)
        {
            return ErrorResult("contractId is required.");
        }

        var contract = await dbContext.Contracts
            .AsNoTracking()
            .Where(c => c.Id == contractId.Value)
            .Select(c => new
            {
                c.Id,
                c.Name,
                Status = c.Status.ToString(),
                c.IsPublic,
                FolderName = c.Folder != null ? c.Folder.Name : null,
                CreatedAtUtc = c.CreateTime.ToString("yyyy-MM-dd")
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (contract is null)
        {
            return ErrorResult($"Contract #{contractId.Value} was not found.");
        }

        var ocr = await dbContext.ContractOcrResults
            .AsNoTracking()
            .Where(o => o.ContractId == contractId.Value)
            .Select(o => o.PlainText)
            .FirstOrDefaultAsync(cancellationToken);

        var fullText = ocr ?? string.Empty;
        var offset = Math.Clamp(ReadInt(arguments, "offset") ?? 0, 0, fullText.Length);
        var length = Math.Min(ChunkSize, fullText.Length - offset);
        var nextOffset = offset + length;

        return JToken.FromObject(new
        {
            contract.Id,
            contract.Name,
            contract.Status,
            contract.IsPublic,
            contract.FolderName,
            contract.CreatedAtUtc,
            Offset = offset,
            TotalLength = fullText.Length,
            HasMore = nextOffset < fullText.Length,
            NextOffset = nextOffset < fullText.Length ? (int?)nextOffset : null,
            PlainText = fullText.Substring(offset, length)
        });
    }
}
