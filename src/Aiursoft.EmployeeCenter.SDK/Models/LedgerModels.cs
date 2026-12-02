using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class LedgerEntityDto
{
    public int Id { get; set; }
    public string CompanyName { get; set; } = string.Empty;
    public string? CompanyNameEnglish { get; set; }
    public string EntityCode { get; set; } = string.Empty;
    public string BaseCurrency { get; set; } = "CNY";
}

public sealed class LedgerAccountDto
{
    public int Id { get; set; }
    public int EntityId { get; set; }
    public string AccountName { get; set; } = string.Empty;
    public string AccountType { get; set; } = string.Empty;
    public string Currency { get; set; } = "CNY";
    public bool IsArchived { get; set; }
    public bool ShowInDashboard { get; set; }
    public decimal Balance { get; set; }
    public DateTime CreationTime { get; set; }
}

public sealed class LedgerTransactionDto
{
    public int Id { get; set; }
    public int EntityId { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public int SourceAccountId { get; set; }
    public string? SourceAccountName { get; set; }
    public string? SourceCurrency { get; set; }
    public int DestinationAccountId { get; set; }
    public string? DestinationAccountName { get; set; }
    public string? DestinationCurrency { get; set; }
    public decimal Amount { get; set; }
    public decimal ExchangeRate { get; set; }
    public decimal ConvertedAmount { get; set; }
    public string? InvoicePath { get; set; }
    public string? InvoiceUrl { get; set; }
    public long? InvoiceSizeBytes { get; set; }
    public string? InvoiceSha256 { get; set; }
    public string? MT103Path { get; set; }
    public string? MT103Url { get; set; }
    public long? MT103SizeBytes { get; set; }
    public string? MT103Sha256 { get; set; }
    public string? PaymentVoucherPath { get; set; }
    public string? PaymentVoucherUrl { get; set; }
    public long? PaymentVoucherSizeBytes { get; set; }
    public string? PaymentVoucherSha256 { get; set; }
    public DateTime TransactionTime { get; set; }
    public DateTime CreateTime { get; set; }
    public int OcrAttemptCount { get; set; }
    public int EmptyResultCount { get; set; }
    public DateTime? LastOcrAttemptTime { get; set; }
}

public sealed class TransactionOcrResultDto
{
    public int Id { get; set; }
    public int TransactionId { get; set; }
    public string AttachmentType { get; set; } = string.Empty;
    public string? JsonResult { get; set; }
    public string? PlainText { get; set; }
    public DateTime CreateTime { get; set; }
}

public sealed class ListLedgerEntitiesResponse : AiurResponse
{
    public List<LedgerEntityDto> Entities { get; set; } = [];
}

public sealed class ListLedgerAccountsResponse : AiurResponse
{
    public int EntityId { get; set; }
    public string EntityName { get; set; } = string.Empty;
    public string BaseCurrency { get; set; } = "CNY";
    public List<LedgerAccountDto> Accounts { get; set; } = [];
}

public sealed class LedgerAccountResponse : AiurResponse
{
    public LedgerAccountDto Account { get; set; } = new();
}

public sealed class SaveLedgerAccountRequest
{
    [Required]
    [MaxLength(200)]
    public string AccountName { get; set; } = string.Empty;

    [Required]
    [MaxLength(32)]
    public string AccountType { get; set; } = "Asset";

    [Required]
    [MaxLength(10)]
    public string Currency { get; set; } = "CNY";

    public bool ShowInDashboard { get; set; }

    public bool IsArchived { get; set; }
}

public sealed class ListLedgerTransactionsResponse : AiurResponse
{
    public int EntityId { get; set; }
    public string EntityName { get; set; } = string.Empty;
    public int TotalCount { get; set; }
    public int Skip { get; set; }
    public int Take { get; set; }
    public List<LedgerTransactionDto> Transactions { get; set; } = [];
}

public sealed class LedgerTransactionResponse : AiurResponse
{
    public LedgerTransactionDto Transaction { get; set; } = new();
}

public sealed class SaveLedgerTransactionRequest
{
    [Required]
    [MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    [MaxLength(4000)]
    public string? Notes { get; set; }

    [Required]
    public int SourceAccountId { get; set; }

    [Required]
    public int DestinationAccountId { get; set; }

    [Range(0.0001, double.MaxValue)]
    public decimal Amount { get; set; }

    [Range(0.0000001, double.MaxValue)]
    public decimal ExchangeRate { get; set; } = 1;

    [MaxLength(500)]
    public string? InvoicePath { get; set; }

    [MaxLength(500)]
    public string? MT103Path { get; set; }

    [MaxLength(500)]
    public string? PaymentVoucherPath { get; set; }

    public DateTime? TransactionTime { get; set; }

    [MaxLength(200)]
    public string? DedupeKey { get; set; }
}

public sealed class TransactionOcrResultsResponse : AiurResponse
{
    public int TransactionId { get; set; }
    public int OcrAttemptCount { get; set; }
    public int EmptyResultCount { get; set; }
    public DateTime? LastOcrAttemptTime { get; set; }
    public List<TransactionOcrResultDto> Results { get; set; } = [];
}

public sealed class LedgerSummaryResponse : AiurResponse
{
    public int EntityId { get; set; }
    public string EntityName { get; set; } = string.Empty;
    public string BaseCurrency { get; set; } = "CNY";
    public int Year { get; set; }
    public int? Month { get; set; }
    public int? AccountId { get; set; }
    public List<LedgerAccountDto> Accounts { get; set; } = [];
    public decimal FilteredAccountBalance { get; set; }
    public decimal TotalAssets { get; set; }
    public decimal TotalLiabilities { get; set; }
    public decimal TotalEquity { get; set; }
    public decimal TotalInflow { get; set; }
    public decimal TotalOutflow { get; set; }
    public decimal RevenueForPeriod { get; set; }
    public decimal ExpensesForPeriod { get; set; }
    public decimal NetIncomeForPeriod { get; set; }
    public decimal MonthlyBurnRate { get; set; }
    public decimal? RunwayMonths { get; set; }
}

public sealed class LedgerChartResponse : AiurResponse
{
    public int EntityId { get; set; }
    public int Year { get; set; }
    public int? AccountId { get; set; }
    public List<string> Labels { get; set; } = [];
    public List<decimal> InflowData { get; set; } = [];
    public List<decimal> OutflowData { get; set; } = [];
}

public sealed class LedgerAssetTrendResponse : AiurResponse
{
    public int EntityId { get; set; }
    public int Year { get; set; }
    public int? AccountId { get; set; }
    public List<string> Labels { get; set; } = [];
    public List<decimal?> AssetData { get; set; } = [];
    public List<decimal?> LiabilityData { get; set; } = [];
    public List<decimal?> NetData { get; set; } = [];
}

public sealed class LedgerDistributionItemDto
{
    public string AccountName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
}

public sealed class LedgerDistributionResponse : AiurResponse
{
    public int EntityId { get; set; }
    public int AccountId { get; set; }
    public int Year { get; set; }
    public int? Month { get; set; }
    public List<LedgerDistributionItemDto> InflowDistribution { get; set; } = [];
    public List<LedgerDistributionItemDto> OutflowDistribution { get; set; } = [];
}
