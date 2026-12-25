using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public enum SupplierInvoiceExtractionStatus { Complete, NeedsReview, NeedsOcr, Unsupported, Failed }

public class SupplierInvoiceExtraction
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid PurchaseOrderId { get; init; }
    [ForeignKey(nameof(PurchaseOrderId))] public PurchaseOrder? PurchaseOrder { get; init; }
    public Guid AttachmentId { get; init; }
    [ForeignKey(nameof(AttachmentId))] public Attachment? Attachment { get; init; }
    [Required, MaxLength(64)] public required string SourceSha256 { get; set; }
    public SupplierInvoiceExtractionStatus Status { get; set; }
    [MaxLength(100)] public string? InvoiceNumber { get; set; }
    public DateTime? IssueDate { get; set; }
    public decimal? GrossAmount { get; set; }
    [MaxLength(200)] public string? Seller { get; set; }
    [MaxLength(10)] public string? Currency { get; set; }
    [MaxLength(1000)] public string? Error { get; set; }
    public int Attempts { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime CompletedAt { get; set; }
    [Required, MaxLength(255)] public required string TriggeredById { get; set; }
}
