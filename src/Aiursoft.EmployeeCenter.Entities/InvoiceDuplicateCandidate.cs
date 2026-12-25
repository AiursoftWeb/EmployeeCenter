using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public enum InvoiceDuplicateDisposition
{
    Pending,
    Cleared,
    ConfirmedDuplicate
}

public class InvoiceDuplicateCandidate : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid FirstDocumentId { get; init; }
    [ForeignKey(nameof(FirstDocumentId))] public InvoiceDocument? FirstDocument { get; init; }
    public Guid SecondDocumentId { get; init; }
    [ForeignKey(nameof(SecondDocumentId))] public InvoiceDocument? SecondDocument { get; init; }
    [Required, MaxLength(100)] public required string RuleCode { get; init; }
    [Required, MaxLength(1000)] public required string Reasons { get; set; }
    public decimal Score { get; set; }
    [Required, MaxLength(50)] public required string DetectorVersion { get; set; }
    [Required, MaxLength(64)] public required string FirstDocumentFingerprint { get; set; }
    [Required, MaxLength(64)] public required string SecondDocumentFingerprint { get; set; }
    public InvoiceDuplicateDisposition Disposition { get; set; } = InvoiceDuplicateDisposition.Pending;
    [MaxLength(255)] public string? ReviewedById { get; set; }
    [ForeignKey(nameof(ReviewedById))] public User? ReviewedBy { get; set; }
    [MaxLength(100)] public string? ReviewedByDisplayName { get; set; }
    [MaxLength(1000)] public string? ReviewComment { get; set; }
    public DateTime DetectedAt { get; init; } = DateTime.UtcNow;
    public DateTime? ReviewedAt { get; set; }
    public long Version { get; set; }
}

public enum InvoiceDocumentFormat
{
    Pdf,
    RasterImage,
    Ofd,
    Other
}
