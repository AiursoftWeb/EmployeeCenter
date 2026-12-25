using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ExpenseClaim : IConcurrencyVersioned
{
    [Key]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required]
    [MaxLength(30)]
    public required string ClaimNo { get; set; }

    [Required]
    [MaxLength(255)]
    public required string SubmitterId { get; set; }

    [ForeignKey(nameof(SubmitterId))]
    public User? Submitter { get; set; }

    [MaxLength(100)]
    public required string SubmitterDisplayName { get; set; }

    public int? CompanyEntityId { get; set; }

    [ForeignKey(nameof(CompanyEntityId))]
    public CompanyEntity? CompanyEntity { get; set; }

    [Required]
    [MaxLength(200)]
    public required string Title { get; set; }

    [MaxLength(1000)]
    public string? Purpose { get; set; }

    [Required]
    [MaxLength(10)]
    public string ClaimCurrency { get; set; } = "CNY";

    public decimal? SubmittedTotal { get; set; }

    public decimal? ApprovedTotal { get; set; }

    public ExpenseClaimBusinessStatus BusinessStatus { get; set; } = ExpenseClaimBusinessStatus.Draft;

    public ExpenseApprovalStatus ApprovalStatus { get; set; } = ExpenseApprovalStatus.NotStarted;

    public ExpenseInvoiceComplianceStatus InvoiceComplianceStatus { get; set; } = ExpenseInvoiceComplianceStatus.NotChecked;

    public ExpensePaymentStatus PaymentStatus { get; set; } = ExpensePaymentStatus.NotStarted;

    public DateTime CreationTime { get; init; } = DateTime.UtcNow;

    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;

    public DateTime? SubmittedAt { get; set; }

    public DateTime? ApprovedAt { get; set; }

    public DateTime? PaidAt { get; set; }

    [MaxLength(255)]
    public string? PaidById { get; set; }

    [ForeignKey(nameof(PaidById))]
    public User? PaidBy { get; set; }

    [MaxLength(500)]
    public string? FinanceComment { get; set; }

    [MaxLength(100)]
    public string? LegacySource { get; set; }

    [MaxLength(100)]
    public string? LegacyId { get; set; }

    [MaxLength(4000)]
    public string? LegacyMigrationMetadataJson { get; set; }

    public long Version { get; set; }

    public ICollection<ExpenseItem> Items { get; init; } = new List<ExpenseItem>();

    public ICollection<ExpenseApprovalTask> ApprovalTasks { get; init; } = new List<ExpenseApprovalTask>();

    public ICollection<ExpenseClaimStatusHistory> StatusHistory { get; init; } = new List<ExpenseClaimStatusHistory>();

    public ICollection<ExpenseInvoiceValidationIssue> InvoiceValidationIssues { get; init; } = new List<ExpenseInvoiceValidationIssue>();

    public ICollection<ExpenseStandardEvaluation> StandardEvaluations { get; init; } = new List<ExpenseStandardEvaluation>();
}
