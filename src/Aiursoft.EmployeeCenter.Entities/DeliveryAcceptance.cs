using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class DeliveryAcceptance : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    [Required, MaxLength(30)] public required string AcceptanceNo { get; set; }
    public Guid PurchaseOrderId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(PurchaseOrderId))] public PurchaseOrder? PurchaseOrder { get; set; }
    public decimal Amount { get; set; }
    [Required, MaxLength(10)] public required string Currency { get; set; }
    public DateTime AcceptedAt { get; set; }
    public DateTime DueDate { get; set; }
    [MaxLength(500)] public string? Note { get; set; }
    public DeliveryAcceptanceStatus Status { get; set; } = DeliveryAcceptanceStatus.Draft;
    [MaxLength(255)] public string? AcceptedById { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(AcceptedById))] public User? AcceptedBy { get; set; }
    [MaxLength(100)] public string? AcceptedByDisplayName { get; set; }
    [MaxLength(255)] public string? SubmittedById { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(SubmittedById))] public User? SubmittedBy { get; set; }
    [MaxLength(100)] public string? SubmittedByDisplayName { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public bool? IsCompleteReceiptDeclared { get; set; }
    public long ReceivingVersion { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public int ApprovalAttempt { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public long Version { get; set; }
    [InverseProperty(nameof(DeliveryAcceptanceLine.DeliveryAcceptance))]
    public ICollection<DeliveryAcceptanceLine> Lines { get; init; } = new List<DeliveryAcceptanceLine>();
    [InverseProperty(nameof(DeliveryAcceptanceApprovalTask.DeliveryAcceptance))]
    public ICollection<DeliveryAcceptanceApprovalTask> ApprovalTasks { get; init; } = new List<DeliveryAcceptanceApprovalTask>();
    public Payable? Payable { get; set; }
}
