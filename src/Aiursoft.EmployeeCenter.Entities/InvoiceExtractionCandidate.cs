using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public enum InvoiceCandidateField
{
    InvoiceNumber,
    InvoiceCode,
    DocumentType,
    SellerName,
    SellerTaxIdentifier,
    BuyerTaxIdentifier,
    IssueDate,
    GrossAmount,
    Currency,
    NetAmount,
    TaxAmount,
    TaxRate,
    TaxTreatment
}

public class InvoiceExtractionCandidate
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid DocumentExtractionId { get; init; }
    [ForeignKey(nameof(DocumentExtractionId))] public DocumentExtraction? DocumentExtraction { get; init; }
    public InvoiceCandidateField Field { get; init; }
    [Required, MaxLength(500)] public required string RawValue { get; init; }
    [MaxLength(500)] public string? NormalizedValue { get; init; }
    public DateTime? DateValue { get; init; }
    public decimal? DecimalValue { get; init; }
    public decimal Confidence { get; init; }
    [MaxLength(100)] public string? Source { get; init; }
    public int? PageNumber { get; init; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
}

public class InvoiceConfirmationRecord
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid InvoiceDocumentId { get; init; }
    [ForeignKey(nameof(InvoiceDocumentId))] public InvoiceDocument? InvoiceDocument { get; init; }
    public Guid? DocumentExtractionId { get; init; }
    [MaxLength(100)] public string? CandidateInvoiceNumber { get; init; }
    [MaxLength(200)] public string? CandidateSellerName { get; init; }
    [MaxLength(100)] public string? CandidateSellerTaxIdentifier { get; init; }
    public DateTime? CandidateIssueDate { get; init; }
    public decimal? CandidateGrossAmount { get; init; }
    [MaxLength(100)] public required string ConfirmedInvoiceNumber { get; init; }
    [MaxLength(200)] public string? ConfirmedSellerName { get; init; }
    [MaxLength(100)] public required string ConfirmedSellerTaxIdentifier { get; init; }
    public DateTime ConfirmedIssueDate { get; init; }
    public decimal ConfirmedGrossAmount { get; init; }
    [Required, MaxLength(1000)] public required string Differences { get; init; }
    [Required, MaxLength(255)] public required string ConfirmedById { get; init; }
    [MaxLength(100)] public required string ConfirmedByDisplayName { get; init; }
    public DateTime ConfirmedAt { get; init; } = DateTime.UtcNow;
}
