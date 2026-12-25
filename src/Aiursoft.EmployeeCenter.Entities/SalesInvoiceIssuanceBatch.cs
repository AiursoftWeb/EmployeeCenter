using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class SalesInvoiceIssuanceBatch : IConcurrencyVersioned
{
    [Key]
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid InvoiceApplicationId { get; set; }
    [ForeignKey(nameof(InvoiceApplicationId))]
    public InvoiceApplication? InvoiceApplication { get; set; }

    [MaxLength(255)]
    public required string SubmittedById { get; set; }
    [ForeignKey(nameof(SubmittedById))]
    public User? SubmittedBy { get; set; }

    [MaxLength(100)]
    public required string SubmittedByDisplayName { get; set; }
    public DateTime SubmittedAt { get; init; } = DateTime.UtcNow;
    public SalesInvoiceIssuanceBatchStatus Status { get; set; } = SalesInvoiceIssuanceBatchStatus.Recognizing;
    public decimal ExpectedGrossAmount { get; set; }
    public decimal? RecognizedGrossAmount { get; set; }

    [MaxLength(1000)]
    public string? FailureReason { get; set; }
    public DateTime? FinalizedAt { get; set; }
    public long Version { get; set; }

    public ICollection<InvoiceDocument> Documents { get; init; } = new List<InvoiceDocument>();
}
