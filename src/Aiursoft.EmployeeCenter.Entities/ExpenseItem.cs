using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ExpenseItem : IConcurrencyVersioned
{
    [Key]
    public long Id { get; init; }

    public Guid ExpenseClaimId { get; set; }

    [ForeignKey(nameof(ExpenseClaimId))]
    public ExpenseClaim? ExpenseClaim { get; set; }

    public int Sequence { get; set; }

    public DateTime ExpenseDate { get; set; }

    [Required]
    [MaxLength(50)]
    public required string CategoryCode { get; set; }

    [Required]
    [MaxLength(500)]
    public required string Description { get; set; }

    [MaxLength(200)]
    public string? Merchant { get; set; }

    public decimal OriginalAmount { get; set; }

    [Required]
    [MaxLength(10)]
    public string OriginalCurrency { get; set; } = "CNY";

    public decimal ExchangeRate { get; set; } = 1;

    public decimal ReimbursableAmount { get; set; }

    public decimal? ApprovedAmount { get; set; }

    public int? CostObjectId { get; set; }

    [ForeignKey(nameof(CostObjectId))]
    public CostObject? CostObject { get; set; }

    [MaxLength(50)]
    public string? PaymentMethod { get; set; }

    [MaxLength(255)]
    public string? PaidById { get; set; }

    [ForeignKey(nameof(PaidById))]
    public User? PaidBy { get; set; }

    [MaxLength(100)]
    public string? PaidByDisplayName { get; set; }

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;

    public bool IsDeleted { get; set; }

    public DateTime? DeletedAt { get; set; }

    public long Version { get; set; }

    public ExpenseTransportDetail? TransportDetail { get; set; }

    public ExpenseLodgingDetail? LodgingDetail { get; set; }

    public ExpenseMealDetail? MealDetail { get; set; }

    public ExpensePrivateCarDetail? PrivateCarDetail { get; set; }

    public ExpenseFuelDetail? FuelDetail { get; set; }

    public ExpenseTollDetail? TollDetail { get; set; }

    public ExpenseParkingDetail? ParkingDetail { get; set; }

    public ExpenseRideHailingDetail? RideHailingDetail { get; set; }

    public ExpenseNoInvoiceException? NoInvoiceException { get; set; }

    public ICollection<ExpenseDetailValue> DetailValues { get; init; } = new List<ExpenseDetailValue>();

    public ICollection<ExpenseStandardEvaluation> StandardEvaluations { get; init; } = new List<ExpenseStandardEvaluation>();

    public ICollection<ExpenseCostAllocation> CostAllocations { get; init; } = new List<ExpenseCostAllocation>();

    public ICollection<InvoiceDocument> InvoiceDocuments { get; init; } = new List<InvoiceDocument>();
}
