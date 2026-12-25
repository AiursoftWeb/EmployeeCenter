using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Services.Payments;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CurrencyViewModels;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.PaymentViewModels;

public class ProjectFinancePortfolioViewModel : UiStackLayoutViewModel
{
    public ProjectFinancePortfolioViewModel() => PageTitle = "Project Finance Dashboards";
    public IReadOnlyList<Project> Projects { get; set; } = [];
}

public class ProjectFinanceViewModel : UiStackLayoutViewModel
{
    public ProjectFinanceViewModel() => PageTitle = "Project Finance";
    public required Project Project { get; set; }
    public IReadOnlyList<ProjectBudget> Budgets { get; set; } = [];
    public IReadOnlyList<ProjectCost> Costs { get; set; } = [];
    public decimal Budget { get; set; }
    public decimal Committed { get; set; }
    public decimal Actual { get; set; }
    public decimal Available { get; set; }
    public bool Controlled { get; set; }
    public bool CanManageBudget { get; set; }
    public bool CanViewDashboard { get; set; }
    public bool CanOpenContracts { get; set; }
    public bool CanOpenReceipts { get; set; }
    public bool CanOpenPayables { get; set; }
    public bool CanApprovePayments { get; set; }
    public bool CanExecutePayments { get; set; }
    public ProjectFinanceDashboard? Dashboard { get; set; }
}

public class BudgetEditorViewModel
{
    [Range(typeof(decimal), "0", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal Amount { get; set; }
    [DataType(DataType.Date)] public DateTime EffectiveFrom { get; set; } = DateTime.UtcNow.Date;
    [MaxLength(500)] public string? Reason { get; set; }
}

public class PaymentIndexViewModel : UiStackLayoutViewModel
{
    public PaymentIndexViewModel() => PageTitle = "Payments";
    public IReadOnlyList<Payment> Payments { get; set; } = [];
    public IReadOnlyList<Payment> TaskPayments { get; set; } = [];
    public IReadOnlyList<Guid> ApprovalPaymentIds { get; set; } = [];
    public IReadOnlyList<Guid> ExecutionPaymentIds { get; set; } = [];
    public PaymentHistoryQuery History { get; set; } = new();
    public int TotalCount { get; set; }
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)History.PageSize));
    public string? DateError { get; set; }
    public bool CanCreatePayments { get; set; }
    public bool CanRequestSupplierPayment { get; set; }
    public IReadOnlyList<PayablePaymentEntry> PendingSupplierPayments { get; set; } = [];
}

public class DirectPaymentEditorViewModel : UiStackLayoutViewModel
{
    public DirectPaymentEditorViewModel() => PageTitle = "直接付款（非采购应付）";
    [Range(1, int.MaxValue)] public int CompanyEntityId { get; set; }
    public string? PayeeUserId { get; set; }
    [MaxLength(100)] public string? PayeeDisplayName { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal Amount { get; set; }
    [Required, MaxLength(10)] public string Currency { get; set; } = "CNY";
    [Required, MaxLength(500)] public string Description { get; set; } = string.Empty;
    [Range(1, int.MaxValue)] public int CostObjectId { get; set; }
    public IReadOnlyList<CompanyEntity> Companies { get; set; } = [];
    public IReadOnlyList<User> Users { get; set; } = [];
    public IReadOnlyList<CostObject> CostObjects { get; set; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; set; } = [];
}

public class PayablePaymentEditorViewModel : UiStackLayoutViewModel
{
    public PayablePaymentEditorViewModel() => PageTitle = "供应商应付付款";
    public IReadOnlyList<PayablePaymentEntry> Entries { get; set; } = [];
    public PayablePaymentEntry? Selected { get; set; }
    [Required] public Guid PayableId { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal Amount { get; set; }
    public IReadOnlyList<Payable> Payables { get; set; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; set; } = [];
}

public class PaymentDetailsViewModel : UiStackLayoutViewModel
{
    public PaymentDetailsViewModel() => PageTitle = "Payment Details";
    public required Payment Payment { get; set; }
    public PaymentApprovalTask? CurrentTask { get; set; }
    public IReadOnlyList<FinanceAccount> SourceAccounts { get; set; } = [];
    public IReadOnlyList<FinanceAccount> DestinationAccounts { get; set; } = [];
    public bool CanSubmit { get; set; }
    public bool CanApproveFinance { get; set; }
    public bool CanExecute { get; set; }
    public string? PaymentVoucherPreviewUrl { get; set; }
    public bool CanPreviewPaymentVoucher { get; set; }
    public string? PayableVoucherUploadUrl { get; set; }
    public string? EvidenceSubmittedByDisplayName { get; set; }
    public bool CanVerifyHistoricalEvidence { get; set; }
}

public class PaymentExecutionViewModel
{
    public bool RecipientVerified { get; set; }
    [MaxLength(100)] public string? BankTransferReference { get; set; }
    [MaxLength(500)] public string? PaymentVoucherPath { get; set; }
}

public class PaymentEvidenceCorrectionViewModel
{
    [Required, MaxLength(200)] public string RecipientBankName { get; set; } = string.Empty;
    [Required, MaxLength(100)] public string RecipientAccountName { get; set; } = string.Empty;
    [Required, MaxLength(100)] public string RecipientBankAccount { get; set; } = string.Empty;
    [Required, MaxLength(100)] public string BankTransferReference { get; set; } = string.Empty;
    [Required, MaxLength(500)] public string PaymentVoucherPath { get; set; } = string.Empty;
}

public class PaymentActionViewModel
{
    [Range(1, long.MaxValue)] public long TaskId { get; set; }
    [Required] public PaymentApprovalTaskStatus Action { get; set; }
    [Required, MaxLength(500)] public string Comment { get; set; } = string.Empty;
}
