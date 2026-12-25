using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class InvoiceAllocation : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public Guid InvoiceDocumentId { get; set; }
    [ForeignKey(nameof(InvoiceDocumentId))] public InvoiceDocument? InvoiceDocument { get; set; }
    public long ExpenseItemId { get; set; }
    [ForeignKey(nameof(ExpenseItemId))] public ExpenseItem? ExpenseItem { get; set; }
    public decimal Amount { get; set; }
    public InvoiceAllocationStatus Status { get; set; } = InvoiceAllocationStatus.Active;
    [MaxLength(255)] public string? AllocatedById { get; set; }
    [ForeignKey(nameof(AllocatedById))] public User? AllocatedBy { get; set; }
    [MaxLength(100)] public string? AllocatedByDisplayName { get; set; }
    public DateTime ReservedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReleasedAt { get; set; }
    public long Version { get; set; }
}
