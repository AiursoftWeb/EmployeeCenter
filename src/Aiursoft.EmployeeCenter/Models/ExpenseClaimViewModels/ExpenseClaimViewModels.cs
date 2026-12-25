using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Models.CurrencyViewModels;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.ExpenseClaimViewModels;

public class ExpenseClaimIndexViewModel : UiStackLayoutViewModel
{
    public ExpenseClaimIndexViewModel() => PageTitle = "My Expense Claims";

    public IReadOnlyList<ExpenseClaim> Claims { get; init; } = [];
}

public class ExpenseClaimEditorViewModel : UiStackLayoutViewModel
{
    public ExpenseClaimEditorViewModel() => PageTitle = "Create Expense Claim";

    public Guid? Id { get; set; }
    public long Version { get; set; }
    public bool IsNew => !Id.HasValue;

    [Required]
    [MaxLength(200)]
    [Display(Name = "Claim Title")]
    public string Title { get; set; } = string.Empty;

    [MaxLength(1000)]
    [Display(Name = "Purpose")]
    public string? Purpose { get; set; }

    [Required]
    [MaxLength(10)]
    [Display(Name = "Claim Currency")]
    public string Currency { get; set; } = "CNY";

    [Display(Name = "Company Entity")]
    public int? CompanyEntityId { get; set; }

    public IReadOnlyList<CompanyEntity> CompanyEntities { get; set; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; set; } = [];
}

public class AddExpenseItemViewModel
{
    [Required]
    [DataType(DataType.Date)]
    public DateTime ExpenseDate { get; set; } = DateTime.UtcNow.Date;

    [Required]
    [MaxLength(50)]
    public string CategoryCode { get; set; } = string.Empty;

    [Required]
    [MaxLength(500)]
    public string Description { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? Merchant { get; set; }

    [Range(typeof(decimal), "0.0001", "999999999999999.9999", ParseLimitsInInvariantCulture = true)]
    public decimal OriginalAmount { get; set; }

    [Required]
    [MaxLength(10)]
    public string OriginalCurrency { get; set; } = "CNY";

    public decimal ExchangeRate { get; set; } = 1;

    public decimal ReimbursableAmount { get; set; }

    [Required]
    [MaxLength(50)]
    [Display(Name = "Payment Source")]
    public string PaymentSource { get; set; } = string.Empty;

    [Range(1, int.MaxValue)]
    public int CostObjectId { get; set; }

    [MaxLength(200)] public string? TransportOrigin { get; set; }
    [MaxLength(200)] public string? TransportDestination { get; set; }
    public ExpenseTransportMode? TransportMode { get; set; }

    [DataType(DataType.Date)] public DateTime? CheckInDate { get; set; }
    [DataType(DataType.Date)] public DateTime? CheckOutDate { get; set; }
    [MaxLength(100)] public string? City { get; set; }
    [MaxLength(6)] public string? LodgingCityCode { get; set; }
    [MaxLength(200)] public string? HotelName { get; set; }
    [MaxLength(50)] public string? MealType { get; set; }
    [Range(1, 10000)] public int? AttendeeCount { get; set; }
    [MaxLength(500)] public string? BusinessPurpose { get; set; }
    [MaxLength(200)] public string? DiningLocation { get; set; }
    [MaxLength(200)] public string? PrivateCarOrigin { get; set; }
    [MaxLength(200)] public string? PrivateCarDestination { get; set; }
    [Range(typeof(decimal), "0.0001", "100000", ParseLimitsInInvariantCulture = true)] public decimal? PrivateCarDistanceKm { get; set; }
    [Range(typeof(decimal), "0.0001", "10000", ParseLimitsInInvariantCulture = true)] public decimal? RatePerKm { get; set; }
    [MaxLength(30)] public string? VehiclePlate { get; set; }
    [MaxLength(200)] public string? FuelOrigin { get; set; }
    [MaxLength(200)] public string? FuelDestination { get; set; }
    [Range(typeof(decimal), "0.0001", "100000", ParseLimitsInInvariantCulture = true)] public decimal? FuelDistanceKm { get; set; }
    [MaxLength(200)] public string? TollOrigin { get; set; }
    [MaxLength(200)] public string? TollDestination { get; set; }
    [MaxLength(200)] public string? ParkingLocation { get; set; }
    public DateTime? ParkingStartedAt { get; set; }
    public DateTime? ParkingEndedAt { get; set; }
    [MaxLength(200)] public string? PickupLocation { get; set; }
    [MaxLength(200)] public string? DropoffLocation { get; set; }
    public List<ExpenseDynamicFieldViewModel> DynamicFields { get; set; } = [];
}

public class ExpenseDynamicFieldViewModel
{
    public long DefinitionId { get; set; }
    [MaxLength(1000)] public string? Value { get; set; }
}

public class ExpenseItemProjectOwnershipViewModel
{
    [Range(1, long.MaxValue)]
    public long ItemId { get; set; }

    [Range(1, int.MaxValue)]
    public int CostObjectId { get; set; }

    [Range(0, long.MaxValue)]
    public long ItemVersion { get; set; }
}

public class AddExpenseAttachmentViewModel
{
    [Required]
    [MaxLength(500)]
    [RegularExpression(@"^business-attachments/.*", ErrorMessage = "Invalid business attachment path.")]
    public string StoragePath { get; set; } = string.Empty;

    [Required]
    public AttachmentCategory Category { get; set; } = AttachmentCategory.General;
}

public class NoInvoiceRequestViewModel
{
    public long ExpenseItemId { get; set; }
    public NoInvoiceReasonCode ReasonCode { get; set; }
    [Required, MaxLength(1000)] public string Explanation { get; set; } = string.Empty;
}

public class NoInvoiceReviewViewModel
{
    [Range(1, long.MaxValue)]
    public long ExceptionId { get; set; }
    [Range(0, long.MaxValue)]
    public long Version { get; set; }
    public NoInvoiceExceptionStatus Action { get; set; }
    [Required, MaxLength(1000)] public string Comment { get; set; } = string.Empty;
}

public class ExpenseApprovalActionViewModel
{
    [Range(1, long.MaxValue)]
    public long TaskId { get; set; }

    [Required]
    public ExpenseApprovalTaskStatus Action { get; set; }

    [Required]
    [MaxLength(500)]
    public string Comment { get; set; } = string.Empty;

    [Range(typeof(decimal), "0", "999999999999999.9999", ParseLimitsInInvariantCulture = true)]
    public decimal? ApprovedTotal { get; set; }
}

public class ExpenseClaimDetailsViewModel : UiStackLayoutViewModel
{
    public ExpenseClaimDetailsViewModel() => PageTitle = "Expense Claim Details";

    public required ExpenseClaim Claim { get; init; }
    public Aiursoft.EmployeeCenter.Services.Expenses.ExpenseInvoiceComplianceResult? InvoiceCompliance { get; init; }
    public IReadOnlyList<ExpenseInvoiceValidationIssue> InvoiceValidationIssues { get; init; } = [];
    public IReadOnlyList<CurrencyOption> CurrencyOptions { get; init; } = [];
    public IReadOnlyList<CostObject> CostObjects { get; init; } = [];
    public IReadOnlyList<User> Users { get; init; } = [];
    public IReadOnlyList<AttachmentLink> Attachments { get; init; } = [];
    public IReadOnlyDictionary<long, IReadOnlyList<ExpenseEvidenceFile>> EvidenceByItem { get; init; } = new Dictionary<long, IReadOnlyList<ExpenseEvidenceFile>>();
    public IReadOnlyList<AttachmentLink> CommonAttachments { get; init; } = [];
    public IReadOnlyDictionary<Guid, InvoiceDocument> InvoiceDocumentsByAttachment { get; init; } = new Dictionary<Guid, InvoiceDocument>();
    public IReadOnlyList<ExpenseDetailDefinition> PurchaseDefinitions { get; init; } = [];
    public IReadOnlyList<ExpenseStandardEvaluation> StandardEvaluations { get; init; } = [];
    public string? AttachmentUploadUrl { get; init; }
    public bool CanEdit { get; init; }
    public bool CanWithdraw { get; init; }
    public bool CanApproveFinance { get; init; }
    public Payment? Payment { get; init; }
    public ExpenseApprovalTask? CurrentTask { get; init; }
}

public class ExpenseApprovalInboxViewModel : UiStackLayoutViewModel
{
    public ExpenseApprovalInboxViewModel() => PageTitle = "Expense Approval Inbox";

    public IReadOnlyList<ExpenseApprovalTask> Tasks { get; init; } = [];
    public IReadOnlyList<ExpenseApprovalTask> History { get; init; } = [];
}
