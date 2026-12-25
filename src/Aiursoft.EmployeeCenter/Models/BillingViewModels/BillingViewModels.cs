using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CurrencyViewModels;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.BillingViewModels;

public class SalesContractIndexViewModel : UiStackLayoutViewModel
{
    public SalesContractIndexViewModel() => PageTitle = "Sales Contracts";
    public IReadOnlyList<SalesContract> Contracts { get; init; } = [];
}

public class SalesContractEditorViewModel : UiStackLayoutViewModel
{
    public SalesContractEditorViewModel() => PageTitle = "Create Sales Contract";
    [Required, MaxLength(50)] public string ContractNo { get; set; } = string.Empty;
    [Required, MaxLength(200)] public string Name { get; set; } = string.Empty;
    [Range(1, int.MaxValue)] public int ProjectId { get; set; }
    [Range(1, int.MaxValue)] public int SellerCompanyEntityId { get; set; }
    [Range(1, int.MaxValue)] public int CustomerId { get; set; }
    public int? ArchiveContractId { get; set; }
    [Required, MaxLength(10)] public string Currency { get; set; } = "CNY";
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal ContractAmount { get; set; }
    [Display(Name = "Tax Rate (%)")]
    [Range(typeof(decimal), "0", "100", ErrorMessage = "Tax Rate must be between 0% and 100%.", ParseLimitsInInvariantCulture = true)]
    public decimal TaxRate { get; set; }
    public bool TaxIncluded { get; set; } = true;
    [MaxLength(200)] public string? InvoiceTitle { get; set; }
    [MaxLength(1000)] public string? PaymentTerms { get; set; }
    [DataType(DataType.Date)] public DateTime SignedAt { get; set; } = DateTime.UtcNow.Date;
    [DataType(DataType.Date)] public DateTime? EffectiveUntil { get; set; }
    public string? OwnerId { get; set; }
    public IReadOnlyList<Project> Projects { get; set; } = [];
    public IReadOnlyList<CompanyEntity> Companies { get; set; } = [];
    public IReadOnlyList<Customer> Customers { get; set; } = [];
    public IReadOnlyList<Contract> Archives { get; set; } = [];
    public IReadOnlyList<User> Users { get; set; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; set; } = [];
}

public class InvoicePlanViewModel : IValidatableObject
{
    [Required, MaxLength(200)] public string StageName { get; set; } = string.Empty;
    public int? ProjectNodeId { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal PlannedAmount { get; set; }
    [DataType(DataType.Date)] public DateTime PlannedInvoiceDate { get; set; } = DateTime.UtcNow.Date;
    [DataType(DataType.Date)] public DateTime? ExpectedReceiptDate { get; set; }
    [MaxLength(500)] public string? TriggerDescription { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ExpectedReceiptDate.HasValue && ExpectedReceiptDate.Value.Date < PlannedInvoiceDate.Date)
        {
            yield return new ValidationResult(
                "Expected receipt date cannot be earlier than planned invoice date.",
                [nameof(ExpectedReceiptDate)]);
        }
    }
}

public class EditInvoicePlanViewModel : UiStackLayoutViewModel, IValidatableObject
{
    public EditInvoicePlanViewModel() => PageTitle = "Edit Invoice Plan";
    [Required] public Guid ContractId { get; set; }
    [Range(1, long.MaxValue)] public long PlanId { get; set; }
    [Range(0, long.MaxValue)] public long Version { get; set; }
    [Required, MaxLength(200)] public string StageName { get; set; } = string.Empty;
    public int? ProjectNodeId { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal PlannedAmount { get; set; }
    [DataType(DataType.Date)] public DateTime PlannedInvoiceDate { get; set; }
    [DataType(DataType.Date)] public DateTime? ExpectedReceiptDate { get; set; }
    [MaxLength(500)] public string? TriggerDescription { get; set; }
    public string ContractNo { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public int CurrencyDecimalPlaces { get; set; } = 2;
    public IReadOnlyList<ProjectNode> ProjectNodeOptions { get; set; } = [];
    public bool HasEffectiveProjectNodes { get; set; }
    public bool CurrentNodeRequiresCorrection { get; set; }
    public string? CurrentNodeLabel { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ExpectedReceiptDate.HasValue && ExpectedReceiptDate.Value.Date < PlannedInvoiceDate.Date)
        {
            yield return new ValidationResult(
                "Expected receipt date cannot be earlier than planned invoice date.",
                [nameof(ExpectedReceiptDate)]);
        }
    }
}

public class SalesContractDetailsViewModel : UiStackLayoutViewModel
{
    public SalesContractDetailsViewModel() => PageTitle = "Sales Contract Details";
    public required SalesContract Contract { get; init; }
    public decimal AvailableAmount { get; init; }
    public decimal BillingLimit { get; init; }
    public decimal PlannedTotal { get; init; }
    public decimal UnplannedAmount => BillingLimit - PlannedTotal;
    public decimal PlanCoveragePercent => BillingLimit <= 0 ? 0 : decimal.Round(PlannedTotal / BillingLimit * 100m, 2, MidpointRounding.AwayFromZero);
    public bool HasExactPlanCoverage => PlannedTotal == BillingLimit;
    public bool HasValidNodeCoverage { get; init; }
    public bool CanActivate => HasExactPlanCoverage && HasValidNodeCoverage;
    public IReadOnlyList<AttachmentLink> Attachments { get; init; } = [];
    public IReadOnlyList<ProjectNode> AddAvailableNodes { get; init; } = [];
    public bool HasEffectiveProjectNodes { get; init; }
    public IReadOnlySet<int> DuplicateProjectNodeIds { get; init; } = new HashSet<int>();
    public IReadOnlySet<long> ReferencedPlanIds { get; init; } = new HashSet<long>();
    public IReadOnlyList<InvoiceApplication> VisibleApplications { get; init; } = [];
    public int CurrencyDecimalPlaces { get; init; } = 2;
    public bool CanManage { get; init; }
    public string? AttachmentUploadUrl { get; init; }
}

public class InvoiceApplicationIndexViewModel : UiStackLayoutViewModel
{
    public InvoiceApplicationIndexViewModel() => PageTitle = "Invoice Applications";
    public IReadOnlyList<InvoiceApplication> Applications { get; init; } = [];
}

public class InvoiceApplicationEditorViewModel : UiStackLayoutViewModel
{
    public InvoiceApplicationEditorViewModel() => PageTitle = "Create Invoice Application";
    public Guid? Id { get; set; }
    public long Version { get; set; }
    public bool IsNew => !Id.HasValue;
    [Required] public Guid SalesContractId { get; set; }
    public long? InvoicePlanId { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal RequestedAmount { get; set; }
    [DataType(DataType.Date)] public DateTime RequestedInvoiceDate { get; set; } = DateTime.UtcNow.Date;
    [MaxLength(1000)] public string? Reason { get; set; }
    public IReadOnlyList<SalesContract> Contracts { get; set; } = [];
    public IReadOnlyList<InvoicePlanOptionViewModel> PlanOptions { get; set; } = [];
}

public class InvoicePlanOptionViewModel
{
    public required Guid ContractId { get; init; }
    public required long PlanId { get; init; }
    public required int DisplayOrder { get; init; }
    public required string StageName { get; init; }
    public string? ProjectNodeName { get; init; }
    public int? ProjectNodeSequence { get; init; }
    public required string Currency { get; init; }
    public required decimal PlannedAmount { get; init; }
    public required DateTime PlannedInvoiceDate { get; init; }
    public required int Sequence { get; init; }
    public required bool IsHistoricalCurrent { get; init; }
}

public class InvoiceApplicationDetailsViewModel : UiStackLayoutViewModel
{
    public InvoiceApplicationDetailsViewModel() => PageTitle = "Invoice Application Details";
    public required InvoiceApplication Application { get; init; }
    public InvoiceApprovalTask? CurrentTask { get; init; }
    public IReadOnlyList<AttachmentLink> Attachments { get; init; } = [];
    public int CurrencyDecimalPlaces { get; init; }
    public string CurrencySymbol { get; init; } = string.Empty;
    public bool CanSubmit { get; init; }
    public bool CanWithdraw { get; init; }
    public bool CanApproveFinance { get; init; }
    public bool CanIssue { get; init; }
    public bool CanAcknowledgeIssuedInvoice { get; init; }
    public string? AttachmentUploadUrl { get; init; }
    public string? IssuedInvoiceUploadUrl { get; init; }
    public IReadOnlyList<InvoiceDocument> IssuedInvoiceDocuments { get; init; } = [];
    public IReadOnlyDictionary<Guid, AttachmentLink> IssuedInvoiceAttachments { get; init; } = new Dictionary<Guid, AttachmentLink>();
}

public class InvoiceApprovalActionViewModel : IValidatableObject
{
    [Range(1, long.MaxValue)] public long TaskId { get; set; }
    public InvoiceApprovalTaskStatus Action { get; set; }
    [MaxLength(500)] public string? Comment { get; set; }
    public bool PermanentRejectConfirmed { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Action is not (InvoiceApprovalTaskStatus.Approved or InvoiceApprovalTaskStatus.Returned or InvoiceApprovalTaskStatus.Rejected))
        {
            yield return new ValidationResult("Select a valid approval action.", [nameof(Action)]);
            yield break;
        }

        if (Action is InvoiceApprovalTaskStatus.Returned or InvoiceApprovalTaskStatus.Rejected && string.IsNullOrWhiteSpace(Comment))
            yield return new ValidationResult("A reason is required when returning or rejecting an invoice application.", [nameof(Comment)]);
        if (Action == InvoiceApprovalTaskStatus.Rejected && !PermanentRejectConfirmed)
            yield return new ValidationResult("Permanent rejection must be explicitly confirmed.", [nameof(PermanentRejectConfirmed)]);
        if (Action != InvoiceApprovalTaskStatus.Rejected && PermanentRejectConfirmed)
            yield return new ValidationResult("Permanent rejection confirmation is only valid for a rejected action.", [nameof(PermanentRejectConfirmed)]);
    }
}

public class QueueIssuedSalesInvoiceViewModel
{
    [Required] public Guid ApplicationId { get; set; }
    [MinLength(1)] public List<QueuedIssuedInvoiceFileViewModel> Files { get; set; } = [];
}

public class QueuedIssuedInvoiceFileViewModel
{
    [Required, MaxLength(500)]
    [RegularExpression(@"^business-attachments/.*", ErrorMessage = "Invalid issued invoice attachment path.")]
    public string StoragePath { get; set; } = string.Empty;
    [Required, MaxLength(255)] public string OriginalFileName { get; set; } = string.Empty;
}

public class ReceivableIndexViewModel : UiStackLayoutViewModel
{
    public ReceivableIndexViewModel() => PageTitle = "Receivables";
    public IReadOnlyList<Receivable> Receivables { get; init; } = [];
}

public class BillingInboxViewModel : UiStackLayoutViewModel
{
    public BillingInboxViewModel() => PageTitle = "Billing Approval Inbox";
    public IReadOnlyList<InvoiceApprovalTask> Tasks { get; init; } = [];
    public IReadOnlyList<InvoiceApprovalTask> History { get; init; } = [];
    public IReadOnlyList<InvoiceApplication> IssuableApplications { get; init; } = [];
}
