using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ExpenseInvoiceValidationIssue
{
    [Key]
    public long Id { get; init; }

    public Guid ExpenseClaimId { get; set; }

    [ForeignKey(nameof(ExpenseClaimId))]
    public ExpenseClaim? ExpenseClaim { get; set; }

    public long? ExpenseItemId { get; set; }

    [ForeignKey(nameof(ExpenseItemId))]
    public ExpenseItem? ExpenseItem { get; set; }

    public Guid? InvoiceDocumentId { get; set; }

    [ForeignKey(nameof(InvoiceDocumentId))]
    public InvoiceDocument? InvoiceDocument { get; set; }

    public ExpenseInvoiceValidationFailureCode FailureCode { get; set; }

    [MaxLength(500)]
    public string? FileName { get; set; }

    public decimal? ExpectedAmount { get; set; }

    public decimal? RecognizedAmount { get; set; }

    [MaxLength(10)]
    public string? Currency { get; set; }

    public DateTime DetectedAt { get; init; } = DateTime.UtcNow;
}
