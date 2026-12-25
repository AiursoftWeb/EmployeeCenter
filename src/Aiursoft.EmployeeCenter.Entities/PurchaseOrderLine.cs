using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class PurchaseOrderLine : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public Guid PurchaseOrderId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(PurchaseOrderId))] public PurchaseOrder? PurchaseOrder { get; set; }
    public int Sequence { get; set; }
    [Required, MaxLength(500)] public required string Description { get; set; }
    [MaxLength(100)] public string? Specification { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal GrossAmount { get; set; }
    public decimal AcceptedAmount { get; set; }
    public bool CreatesAsset { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public long Version { get; set; }
    [InverseProperty(nameof(PurchaseOrderAllocation.PurchaseOrderLine))]
    public ICollection<PurchaseOrderAllocation> Allocations { get; init; } = new List<PurchaseOrderAllocation>();
}
