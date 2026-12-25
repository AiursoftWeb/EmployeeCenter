using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class ReceiptAllocation : IConcurrencyVersioned
{
    [Key]
    public long Id { get; init; }

    public Guid ReceiptId { get; set; }
    [ForeignKey(nameof(ReceiptId))]
    public Receipt? Receipt { get; set; }

    public Guid ReceivableId { get; set; }
    [ForeignKey(nameof(ReceivableId))]
    public Receivable? Receivable { get; set; }

    public decimal Amount { get; set; }
    public ReceiptAllocationStatus Status { get; set; } = ReceiptAllocationStatus.Active;

    [MaxLength(255)] public string? AllocatedById { get; set; }
    [ForeignKey(nameof(AllocatedById))] public User? AllocatedBy { get; set; }
    [MaxLength(100)] public string? AllocatedByDisplayName { get; set; }
    public DateTime AllocatedAt { get; init; } = DateTime.UtcNow;
    public DateTime? CancelledAt { get; set; }
    public long Version { get; set; }
}
