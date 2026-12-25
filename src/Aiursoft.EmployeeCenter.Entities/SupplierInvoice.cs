using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class SupplierInvoice
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid PurchaseOrderId { get; set; }
    [ForeignKey(nameof(PurchaseOrderId))] public PurchaseOrder? PurchaseOrder { get; set; }
    public int SupplierId { get; set; }
    [ForeignKey(nameof(SupplierId))] public Supplier? Supplier { get; set; }
    [Required, MaxLength(100)] public required string InvoiceNumber { get; set; }
    public DateTime IssueDate { get; set; }
    public decimal GrossAmount { get; set; }
    public bool IsUatSimulation { get; set; } = false;
    [Required, MaxLength(10)] public required string Currency { get; set; }
    public Guid AttachmentId { get; set; }
    [ForeignKey(nameof(AttachmentId))] public Attachment? Attachment { get; set; }
    [Required, MaxLength(255)] public required string RegisteredById { get; set; }
    [ForeignKey(nameof(RegisteredById))] public User? RegisteredBy { get; set; }
    public DateTime RegisteredAt { get; init; } = DateTime.UtcNow;
    [Required, MaxLength(500)] public required string ReviewNote { get; set; }
}
