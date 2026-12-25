using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class PurchaseOrder : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    [Required, MaxLength(30)] public required string OrderNo { get; set; }
    public Guid? PurchaseContractId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(PurchaseContractId))] public PurchaseContract? PurchaseContract { get; set; }
    public int BuyerCompanyEntityId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(BuyerCompanyEntityId))] public CompanyEntity? BuyerCompanyEntity { get; set; }
    public int SupplierId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(SupplierId))] public Supplier? Supplier { get; set; }
    [Required, MaxLength(10)] public required string Currency { get; set; }
    public decimal TotalAmount { get; set; }
    [MaxLength(500)] public string? Purpose { get; set; }
    public PurchaseOrderBusinessStatus BusinessStatus { get; set; } = PurchaseOrderBusinessStatus.Draft;
    public PurchaseOrderApprovalStatus ApprovalStatus { get; set; } = PurchaseOrderApprovalStatus.NotStarted;
    [MaxLength(255)] public required string RequestedById { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(RequestedById))] public User? RequestedBy { get; set; }
    [MaxLength(100)] public required string RequestedByDisplayName { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public long Version { get; set; }
    public long ReceivingVersion { get; set; }
    [InverseProperty(nameof(PurchaseOrderLine.PurchaseOrder))]
    public ICollection<PurchaseOrderLine> Lines { get; init; } = new List<PurchaseOrderLine>();
    [InverseProperty(nameof(PurchaseOrderApprovalTask.PurchaseOrder))]
    public ICollection<PurchaseOrderApprovalTask> ApprovalTasks { get; init; } = new List<PurchaseOrderApprovalTask>();
    [InverseProperty(nameof(DeliveryAcceptance.PurchaseOrder))]
    public ICollection<DeliveryAcceptance> Acceptances { get; init; } = new List<DeliveryAcceptance>();
}
