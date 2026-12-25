using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class SupplierInvoicePreparation
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid PurchaseOrderId { get; init; }
    [ForeignKey(nameof(PurchaseOrderId))] public PurchaseOrder? PurchaseOrder { get; init; }
    public int SupplierId { get; init; }
    [ForeignKey(nameof(SupplierId))] public Supplier? Supplier { get; init; }
    public Guid AttachmentId { get; init; }
    [ForeignKey(nameof(AttachmentId))] public Attachment? Attachment { get; init; }
    [Required, MaxLength(100)] public required string InvoiceNumber { get; init; }
    public DateTime IssueDate { get; init; }
    public decimal GrossAmount { get; init; }
    public bool IsUatSimulation { get; init; } = false;
    [Required, MaxLength(10)] public required string Currency { get; init; }
    [Required, MaxLength(255)] public required string PreparedById { get; init; }
    [ForeignKey(nameof(PreparedById))] public User? PreparedBy { get; init; }
    public DateTime PreparedAt { get; init; } = DateTime.UtcNow;
}
