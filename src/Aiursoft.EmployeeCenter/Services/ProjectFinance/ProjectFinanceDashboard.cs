using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Services.ProjectFinance;

public sealed class ProjectFinanceDashboard
{
    public required string Currency { get; init; }
    public DateTime AsOfTime { get; init; }
    public decimal ActiveContractGross { get; init; }
    public decimal IssuedInvoiceNet { get; init; }
    public decimal IssuedInvoiceGross { get; init; }
    public decimal OutstandingReceivable { get; init; }
    public decimal CashReceived { get; init; }
    public decimal LedgerLinkedCashReceived { get; init; }
    public decimal Budget { get; init; }
    public decimal BudgetCommitted { get; init; }
    public decimal CommittedCost { get; init; }
    public decimal ActualCost { get; init; }
    public decimal BudgetAvailable { get; init; }
    public bool BudgetControlled { get; init; }
    public decimal? BudgetUtilizationPercent { get; init; }
    public decimal OutstandingPayable { get; init; }
    public decimal PendingPayment { get; init; }
    public decimal CashPaid { get; init; }
    public decimal InvoiceBasisGrossMargin { get; init; }
    public decimal? InvoiceBasisGrossMarginPercent { get; init; }
    public decimal CashNetFlow { get; init; }
    public int RedAdjustedInvoiceCount { get; init; }
    public IReadOnlyList<ProjectBudgetFinanceLine> Budgets { get; init; } = [];
    public IReadOnlyList<ProjectBudgetCommitmentFinanceLine> Commitments { get; init; } = [];
    public IReadOnlyList<ProjectContractFinanceLine> Contracts { get; init; } = [];
    public IReadOnlyList<ProjectInvoiceFinanceLine> Invoices { get; init; } = [];
    public IReadOnlyList<ProjectInvoiceFinanceLine> RedAdjustedInvoices { get; init; } = [];
    public IReadOnlyList<ProjectReceivableFinanceLine> Receivables { get; init; } = [];
    public IReadOnlyList<ProjectReceiptFinanceLine> Receipts { get; init; } = [];
    public IReadOnlyList<ProjectPayableFinanceLine> Payables { get; init; } = [];
    public IReadOnlyList<ProjectPaymentFinanceLine> Payments { get; init; } = [];
    public IReadOnlyList<ProjectCostFinanceLine> Costs { get; init; } = [];
    public IReadOnlyList<ProjectFinanceCurrencyWarning> CurrencyWarnings { get; init; } = [];
}

public sealed record ProjectBudgetFinanceLine(
    Guid Id,
    int VersionNumber,
    decimal Amount,
    string Currency,
    ProjectBudgetStatus Status,
    DateTime EffectiveFrom,
    string? Reason);

public sealed record ProjectBudgetCommitmentFinanceLine(
    Guid Id,
    int BudgetVersionNumber,
    string SourceType,
    string SourceId,
    decimal Amount,
    BudgetCommitmentStatus Status,
    DateTime CreationTime);

public sealed record ProjectContractFinanceLine(
    Guid Id,
    string ContractNo,
    string Name,
    decimal GrossAmount,
    string Currency,
    DateTime SignedAt);

public sealed record ProjectInvoiceFinanceLine(
    Guid Id,
    Guid InvoiceApplicationId,
    string InvoiceNo,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount,
    string Currency,
    DateTime InvoiceDate,
    DateTime DueDate);

public sealed record ProjectReceivableFinanceLine(
    Guid Id,
    Guid InvoiceApplicationId,
    string InvoiceNo,
    decimal OriginalAmount,
    decimal SettledAmount,
    decimal OutstandingAmount,
    string Currency,
    DateTime DueDate,
    ReceivableStatus Status);

public sealed record ProjectReceiptFinanceLine(
    long AllocationId,
    Guid ReceiptId,
    string ReceiptNo,
    string InvoiceNo,
    decimal Amount,
    string Currency,
    DateTime ReceivedAt,
    bool IsLedgerLinked);

public sealed record ProjectPayableFinanceLine(
    Guid Id,
    string AcceptanceNo,
    string SupplierName,
    decimal OriginalAmount,
    decimal SettledAmount,
    decimal OutstandingAmount,
    string Currency,
    DateTime DueDate,
    PayableStatus Status);

public sealed record ProjectPaymentFinanceLine(
    long AllocationId,
    Guid PaymentId,
    string PaymentNo,
    string PayeeDisplayName,
    decimal Amount,
    string Currency,
    PaymentBusinessStatus Status,
    DateTime? PaidAt);

public sealed record ProjectCostFinanceLine(
    Guid Id,
    string SourceType,
    string SourceId,
    string CostObjectName,
    decimal Amount,
    string Currency,
    ProjectCostStatus Status,
    DateTime CostDate);

public sealed record ProjectFinanceCurrencyWarning(
    string Source,
    string Currency,
    int Count,
    decimal Amount);
