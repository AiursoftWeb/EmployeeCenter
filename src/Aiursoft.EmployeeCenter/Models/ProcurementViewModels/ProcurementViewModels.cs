using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CurrencyViewModels;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.ProcurementViewModels;

public class SupplierIndexViewModel : UiStackLayoutViewModel
{
    public SupplierIndexViewModel() => PageTitle = "Suppliers";
    public IReadOnlyList<Supplier> Suppliers { get; set; } = [];
    public SupplierEditorViewModel Editor { get; set; } = new();
}

public class SupplierEditorViewModel
{
    [Required, MaxLength(30)] public string Code { get; set; } = string.Empty;
    [Required, MaxLength(200)] public string LegalName { get; set; } = string.Empty;
    [MaxLength(100)] public string? ShortName { get; set; }
    [MaxLength(100)] public string? TaxIdentifier { get; set; }
    [MaxLength(100)] public string? ContactName { get; set; }
    [MaxLength(100)] public string? ContactInfo { get; set; }
    [MaxLength(200)] public string? BankName { get; set; }
    [MaxLength(100)] public string? BankAccount { get; set; }
    [MaxLength(100)] public string? BankAccountName { get; set; }
}

public class SupplierBankEditorViewModel : UiStackLayoutViewModel
{
    public SupplierBankEditorViewModel() => PageTitle = "Supplier bank details";
    public int SupplierId { get; set; }
    public long Version { get; set; }
    public string SupplierName { get; set; } = string.Empty;
    [Required, MaxLength(200)] public string BankName { get; set; } = string.Empty;
    [Required, MaxLength(100)] public string BankAccountName { get; set; } = string.Empty;
    [Required, MaxLength(100)] public string BankAccount { get; set; } = string.Empty;
    [Required, MaxLength(500)] public string Reason { get; set; } = string.Empty;
}

public sealed record OrderContractOriginal(Guid OrderId, string OrderNo, Guid AttachmentId, string FileName,
    Guid? ContractId, string? ContractNo);

public class PurchaseContractIndexViewModel : UiStackLayoutViewModel
{
    public IReadOnlyList<OrderContractOriginal> OrderOriginals { get; set; } = [];
    public bool CanCreate { get; set; }
    public PurchaseContractIndexViewModel() => PageTitle = "Procurement Prepayments";
    public bool CanManage { get; set; }
    public IReadOnlySet<Guid> ReviewableContractIds { get; set; } = new HashSet<Guid>();
    public IReadOnlySet<Guid> DeletableContractIds { get; set; } = new HashSet<Guid>();
    public IReadOnlyList<PurchaseContract> Contracts { get; set; } = [];
    public IReadOnlyList<PurchaseContract> ActionableContracts { get; set; } = [];
}

public sealed record ContractBudgetSummary(decimal Budget, decimal Committed, decimal Actual, decimal Available, bool Controlled);

public class PurchaseContractEditorViewModel : UiStackLayoutViewModel
{
    public Dictionary<int, ContractBudgetSummary> ProjectBudgets { get; set; } = [];
    public PurchaseContractEditorViewModel() => PageTitle = "Create Procurement Prepayment Arrangement";
    [Range(1, int.MaxValue)] public int ProjectId { get; set; }
    [Range(1, int.MaxValue)] public int SupplierId { get; set; }
    [Range(1, int.MaxValue)] public int BuyerCompanyEntityId { get; set; }
    public int? ArchiveContractId { get; set; }
    [MaxLength(100)] public string? ExternalContractNo { get; set; }
    [Required, MaxLength(200)] public string Name { get; set; } = string.Empty;
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal ContractAmount { get; set; }
    [Required, MaxLength(10)] public string Currency { get; set; } = "CNY";
    [DataType(DataType.Date)] public DateTime SignedAt { get; set; } = DateTime.UtcNow.Date;
    [DataType(DataType.Date)] public DateTime? EffectiveUntil { get; set; }
    [Required(ErrorMessage = "请填写合同付款条款原文。"), MaxLength(1000)] public string? PaymentTerms { get; set; }
    public ContractPaymentTiming PaymentTiming { get; set; } = ContractPaymentTiming.BeforeDelivery;
    public List<ContractPaymentPlanStage> Stages { get; set; } = [];
    public IReadOnlyList<Project> Projects { get; set; } = [];
    public IReadOnlyList<Supplier> Suppliers { get; set; } = [];
    public IReadOnlyList<CompanyEntity> Companies { get; set; } = [];
    public IReadOnlyList<Contract> Archives { get; set; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; set; } = [];
}

public class ContractPaymentPlanInput
{
    public long Version { get; set; }
    public ContractPaymentTiming Timing { get; set; }
    [Required(ErrorMessage = "请填写合同付款条款原文。"), MaxLength(1000, ErrorMessage = "条款原文不能超过 1000 字。")]
    public string? Terms { get; set; }
    public List<ContractPaymentPlanStage> Stages { get; set; } = [];
}

public class PurchaseContractDetailsViewModel : UiStackLayoutViewModel
{
    public bool CanClaimDuty { get; set; }
    public string? DutyOwnerName { get; set; }
    public string? DutyAssignmentStatus { get; set; }
    public IReadOnlyList<PurchaseOrder> LinkedOrders { get; set; } = [];
    public ContractBudgetSummary? Budget { get; set; }
    public ProjectBudgetCommitment? Reservation { get; set; }
    public bool CanManageArchives { get; set; }
    public bool CanCorrectLegacyContracts { get; set; }
    public IReadOnlyList<User> ProcurementApprovers { get; set; } = [];
    public PurchaseContractDetailsViewModel() => PageTitle = "Procurement Prepayment Arrangement";
    public required PurchaseContract Contract { get; set; }
    public ContractPaymentPlanInput? PostedPlan { get; set; }
    public bool CanConfirm { get; set; }
    public bool CanArchive { get; set; }
    public IReadOnlyList<Contract> AvailableArchives { get; set; } = [];
    public IReadOnlyList<AttachmentLink> Attachments { get; set; } = [];
    public string? AttachmentUploadUrl { get; set; }
    public bool CanManage { get; set; }
}

public class PurchaseOrderIndexViewModel : UiStackLayoutViewModel
{
    public PurchaseOrderIndexViewModel() => PageTitle = "Purchase Orders";
    public IReadOnlyList<PurchaseOrder> ActionableOrders { get; set; } = [];
    public IReadOnlyDictionary<Guid, string?> ReturnedOrderReasons { get; set; } = new Dictionary<Guid, string?>();
    public IReadOnlySet<Guid> DeliveryEligibleOrderIds { get; set; } = new HashSet<Guid>();
    public IReadOnlySet<Guid> ReturnedDeliveryOrderIds { get; set; } = new HashSet<Guid>();
    public IReadOnlyDictionary<Guid, DeliveryAcceptanceApprovalStepType> DeliveryApprovalStepByOrderId { get; set; } = new Dictionary<Guid, DeliveryAcceptanceApprovalStepType>();
    public IReadOnlyList<PurchaseOrder> MyOrders { get; set; } = [];
    public IReadOnlyList<PurchaseOrderApprovalTask> ApprovalHistory { get; set; } = [];
    public IReadOnlyList<DeliveryAcceptanceApplicationTodo> MyDeliveryAcceptanceApplications { get; set; } = [];
}

public sealed record DeliveryAcceptanceLineClaimDisplay(
    Guid DeliveryAcceptanceId,
    string ClaimedById,
    string? ClaimedByDisplayName);

public class PurchaseOrderEditorViewModel : UiStackLayoutViewModel
{
    public PurchaseOrderEditorViewModel() => PageTitle = "Create Purchase Order";
    [Range(1, int.MaxValue)] public int BuyerCompanyEntityId { get; set; }
    [Range(1, int.MaxValue)] public int SupplierId { get; set; }
    public Guid? PurchaseContractId { get; set; }
    [Required, MaxLength(10)] public string Currency { get; set; } = "CNY";
    [MaxLength(500)] public string? Purpose { get; set; }
    public IReadOnlyList<CompanyEntity> Companies { get; set; } = [];
    public IReadOnlyList<Supplier> Suppliers { get; set; } = [];
    public IReadOnlyList<PurchaseContract> Contracts { get; set; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; set; } = [];
}

public class PurchaseOrderLineViewModel
{
    [Required, MaxLength(500)] public string Description { get; set; } = string.Empty;
    [Required, MaxLength(20)] public string Unit { get; set; } = "件";
    [MaxLength(100)] public string? OtherUnit { get; set; }
    [Range(typeof(decimal), "0.000001", "9999999999999.999999", ParseLimitsInInvariantCulture = true)] public decimal Quantity { get; set; }
    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)] public decimal UnitPrice { get; set; }
    [Range(1, int.MaxValue)] public int CostObjectId { get; set; }
}

public class PurchaseOrderActionViewModel : IValidatableObject
{
    [Range(1, long.MaxValue)] public long TaskId { get; set; }
    [Required] public PurchaseOrderApprovalTaskStatus Action { get; set; }
    [Required, MaxLength(500)] public string Comment { get; set; } = string.Empty;
    public bool PermanentRejectConfirmed { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Action == PurchaseOrderApprovalTaskStatus.Rejected && !PermanentRejectConfirmed)
            yield return new ValidationResult("Permanent rejection must be explicitly confirmed.", [nameof(PermanentRejectConfirmed)]);
        if (Action != PurchaseOrderApprovalTaskStatus.Rejected && PermanentRejectConfirmed)
            yield return new ValidationResult("Permanent rejection confirmation is only valid for a rejected action.", [nameof(PermanentRejectConfirmed)]);
    }
}

public class DeliveryAcceptanceViewModel
{
    public Guid PurchaseOrderId { get; set; }
    [Range(1, long.MaxValue)] public long PurchaseOrderLineId { get; set; }
    [Range(typeof(decimal), "0.000001", "9999999999999.999999", ParseLimitsInInvariantCulture = true)] public decimal ReceivedQuantity { get; set; }
    [DataType(DataType.Date)] public DateTime AcceptedAt { get; set; } = DateTime.UtcNow.Date;
    [MaxLength(500)] public string? Note { get; set; }
}

public class DeliveryAcceptanceApplicationLineViewModel
{
    [Range(1, long.MaxValue)] public long PurchaseOrderLineId { get; set; }
    [Range(typeof(decimal), "0", "9999999999999.999999", ParseLimitsInInvariantCulture = true)] public decimal ReceivedQuantity { get; set; }
}

public class DeliveryAcceptanceApplicationViewModel
{
    public Guid PurchaseOrderId { get; set; }
    [Required, MinLength(1)] public List<DeliveryAcceptanceApplicationLineViewModel> Lines { get; set; } = [];
    [DataType(DataType.Date)] public DateTime AcceptedAt { get; set; } = DateTime.UtcNow.Date;
    [MaxLength(500)] public string? Note { get; set; }
    [Required] public bool? IsCompleteReceiptDeclared { get; set; }
    [Required, MaxLength(1000)] public string ReceiptPhotoStoragePath { get; set; } = string.Empty;
    [Required, MaxLength(1000)] public string DeliveryNoteStoragePath { get; set; } = string.Empty;
}

public sealed record DeliveryAcceptanceApplicationTodo(
    Guid PurchaseOrderId,
    string OrderNo,
    string? SupplierLegalName,
    DeliveryAcceptanceStatus Status,
    DateTime SubmittedAt);

public class DeliveryAcceptanceActionViewModel
{
    [Range(1, long.MaxValue)] public long TaskId { get; set; }
    [Required] public DeliveryAcceptanceApprovalTaskStatus Action { get; set; }
    [Required, MaxLength(500)] public string Comment { get; set; } = string.Empty;
}

public sealed record PurchaseOrderBudgetValidationLine(
    int ProjectId,
    string ProjectCode,
    string ProjectName,
    decimal Budget,
    decimal Committed,
    decimal Actual,
    decimal AvailableBeforeOrder,
    decimal OrderAllocation,
    bool IsBudgetControlled,
    bool BudgetAlreadyIncludesOrder,
    decimal ArrangementCredit = 0)
{
    public decimal CoveredByArrangement => BudgetAlreadyIncludesOrder ? 0 : Math.Min(OrderAllocation, ArrangementCredit);
    public decimal AvailableToAdd => AvailableBeforeOrder + ArrangementCredit - OrderAllocation;
    public decimal AvailableAfterOrder => AvailableBeforeOrder - (BudgetAlreadyIncludesOrder ? 0 : OrderAllocation - CoveredByArrangement);
    public bool IsOverBudget => IsBudgetControlled && AvailableAfterOrder < 0;
}

public class PurchaseOrderDetailsViewModel : UiStackLayoutViewModel
{
    public Aiursoft.EmployeeCenter.Services.Procurement.PurchaseOrderInvoiceSummary? InvoiceSummary { get; set; }
    public PurchaseOrderDetailsViewModel() => PageTitle = "Purchase Order";
    public required PurchaseOrder Order { get; set; }
    public IReadOnlyList<PurchaseContractPaymentMilestone> PaymentMilestones { get; set; } = [];
    public bool CanConfigurePaymentMilestones { get; set; }
    public IReadOnlyList<CostObject> CostObjects { get; set; } = [];
    public IReadOnlyDictionary<int, decimal> AvailableBudgetByProjectId { get; set; } = new Dictionary<int, decimal>();
    public IReadOnlyList<PurchaseOrderBudgetValidationLine> BudgetValidation { get; set; } = [];
    public PurchaseOrderApprovalTask? CurrentTask { get; set; }
    public PurchaseOrderApprovalTask? NextApprovalTask { get; set; }
    public IReadOnlyList<DeliveryAcceptanceApprovalTask> DeliveryAcceptanceTasks { get; set; } = [];
    public DeliveryAcceptanceApprovalTask? CurrentDeliveryAcceptanceTask { get; set; }
    public IReadOnlyList<AttachmentLink> Attachments { get; set; } = [];
    public IReadOnlyDictionary<Guid, IReadOnlyList<AttachmentLink>> AcceptanceAttachments { get; set; } = new Dictionary<Guid, IReadOnlyList<AttachmentLink>>();
    public string? AttachmentUploadUrl { get; set; }
    public bool CanEdit { get; set; }
    public bool CanCancel { get; set; }
    public bool CanAccept { get; set; }
    public bool HidePurchaseOrderApprovalHistory { get; set; }
    public bool HideFinancialDetails { get; set; }
    public IReadOnlyDictionary<long, DeliveryAcceptanceLineClaimDisplay> ActiveDeliveryClaimsByLineId { get; set; } = new Dictionary<long, DeliveryAcceptanceLineClaimDisplay>();
}

public class PayableIndexViewModel : UiStackLayoutViewModel
{
    public PayableIndexViewModel() => PageTitle = "Payables";
    public IReadOnlyList<Payable> Payables { get; set; } = [];
    public bool CanCreatePayments { get; set; }
}
