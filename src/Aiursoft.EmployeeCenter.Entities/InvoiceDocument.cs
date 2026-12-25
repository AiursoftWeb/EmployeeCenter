using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class InvoiceDocument : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? ExpenseClaimId { get; set; }
    [ForeignKey(nameof(ExpenseClaimId))] public ExpenseClaim? ExpenseClaim { get; set; }
    public Guid? InvoiceApplicationId { get; set; }
    [ForeignKey(nameof(InvoiceApplicationId))] public InvoiceApplication? InvoiceApplication { get; set; }
    public Guid? SalesInvoiceIssuanceBatchId { get; set; }
    [ForeignKey(nameof(SalesInvoiceIssuanceBatchId))] public SalesInvoiceIssuanceBatch? SalesInvoiceIssuanceBatch { get; set; }
    public DateTime? OperationallyRemovedAt { get; set; }
    [MaxLength(255)] public string? OperationallyRemovedById { get; set; }
    [ForeignKey(nameof(OperationallyRemovedById))] public User? OperationallyRemovedBy { get; set; }
    [MaxLength(500)] public string? OperationalRemovalReason { get; set; }
    // Null is reserved for pre-policy documents whose allocation rows remain immutable audit history.
    public long? ExpenseItemId { get; set; }
    [ForeignKey(nameof(ExpenseItemId))] public ExpenseItem? ExpenseItem { get; set; }
    public Guid PrimaryAttachmentId { get; set; }
    [ForeignKey(nameof(PrimaryAttachmentId))] public Attachment? PrimaryAttachment { get; set; }
    [Required, MaxLength(64)] public required string FileSha256 { get; set; }
    [MaxLength(64)] public string? ConfirmedFileSha256 { get; set; }
    public InvoiceDirection Direction { get; set; } = InvoiceDirection.Input;
    public InvoiceDocumentType DocumentType { get; set; } = InvoiceDocumentType.Unknown;
    public InvoiceDocumentProcessingStatus ProcessingStatus { get; set; } = InvoiceDocumentProcessingStatus.Queued;
    public InvoiceVerificationStatus VerificationStatus { get; set; } = InvoiceVerificationStatus.Pending;
    public InvoiceDuplicateStatus DuplicateStatus { get; set; } = InvoiceDuplicateStatus.Unknown;
    public InvoiceDocumentFormat DocumentFormat { get; set; } = InvoiceDocumentFormat.Other;
    public int NormalizationVersion { get; set; } = 1;
    [MaxLength(64)] public string? IdentityFingerprint { get; set; }
    [MaxLength(50)] public string? InvoiceCode { get; set; }
    [MaxLength(100)] public string? InvoiceNumber { get; set; }
    [MaxLength(200)] public string? SellerName { get; set; }
    [MaxLength(100)] public string? SellerTaxIdentifier { get; set; }
    [MaxLength(100)] public string? BuyerTaxIdentifier { get; set; }
    public DateTime? IssueDate { get; set; }
    public decimal? NetAmount { get; set; }
    public decimal? TaxAmount { get; set; }
    public decimal? TaxRate { get; set; }
    [MaxLength(30)] public string? TaxTreatment { get; set; }
    public decimal? GrossAmount { get; set; }
    [Required, MaxLength(10)] public string Currency { get; set; } = "CNY";
    [MaxLength(255)] public string? ConfirmedById { get; set; }
    [ForeignKey(nameof(ConfirmedById))] public User? ConfirmedBy { get; set; }
    [MaxLength(100)] public string? ConfirmedByDisplayName { get; set; }
    public DateTime? ConfirmedAt { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public long Version { get; set; }
    public long AllocationVersion { get; set; }
    public DocumentProcessingJob? ProcessingJob { get; set; }
    public ICollection<DocumentExtraction> Extractions { get; init; } = new List<DocumentExtraction>();
    public ICollection<InvoiceAllocation> Allocations { get; init; } = new List<InvoiceAllocation>();
    public ICollection<InvoiceConfirmationRecord> ConfirmationRecords { get; init; } = new List<InvoiceConfirmationRecord>();
    public ICollection<InvoiceDuplicateCandidate> DuplicateCandidatesAsFirst { get; init; } = new List<InvoiceDuplicateCandidate>();
    public ICollection<InvoiceDuplicateCandidate> DuplicateCandidatesAsSecond { get; init; } = new List<InvoiceDuplicateCandidate>();
}
