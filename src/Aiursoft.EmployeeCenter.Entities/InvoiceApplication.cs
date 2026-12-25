using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class InvoiceApplication : IConcurrencyVersioned
{
    [Key]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required]
    [MaxLength(30)]
    public required string ApplicationNo { get; set; }

    public Guid SalesContractId { get; set; }
    [ForeignKey(nameof(SalesContractId))]
    public SalesContract? SalesContract { get; set; }

    public long? InvoicePlanId { get; set; }
    [ForeignKey(nameof(InvoicePlanId))]
    public InvoicePlan? InvoicePlan { get; set; }

    [Required]
    [MaxLength(255)]
    public required string ApplicantId { get; set; }
    [ForeignKey(nameof(ApplicantId))]
    public User? Applicant { get; set; }

    [MaxLength(100)]
    public required string ApplicantDisplayName { get; set; }

    public decimal RequestedAmount { get; set; }

    [Required]
    [MaxLength(10)]
    public required string Currency { get; set; }

    [MaxLength(1000)]
    public string? Reason { get; set; }

    public DateTime RequestedInvoiceDate { get; set; }
    public InvoiceApplicationBusinessStatus BusinessStatus { get; set; } = InvoiceApplicationBusinessStatus.Draft;
    public InvoiceApplicationApprovalStatus ApprovalStatus { get; set; } = InvoiceApplicationApprovalStatus.NotStarted;
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime? IssuedInvoiceBatchSubmittedAt { get; set; }
    [MaxLength(255)] public string? IssuedInvoiceBatchSubmittedById { get; set; }
    [ForeignKey(nameof(IssuedInvoiceBatchSubmittedById))] public User? IssuedInvoiceBatchSubmittedBy { get; set; }
    public DateTime? IssuedInvoiceAcknowledgedAt { get; set; }
    [MaxLength(255)] public string? IssuedInvoiceAcknowledgedById { get; set; }
    [ForeignKey(nameof(IssuedInvoiceAcknowledgedById))] public User? IssuedInvoiceAcknowledgedBy { get; set; }
    public long Version { get; set; }

    public ICollection<InvoiceApplicationLine> Lines { get; init; } = new List<InvoiceApplicationLine>();
    public ICollection<InvoiceApprovalTask> ApprovalTasks { get; init; } = new List<InvoiceApprovalTask>();
    public ICollection<SalesInvoice> SalesInvoices { get; init; } = new List<SalesInvoice>();
    public ICollection<SalesInvoiceIssuanceBatch> IssuanceBatches { get; init; } = new List<SalesInvoiceIssuanceBatch>();
}
