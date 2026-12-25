using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class PurchaseOrderAllocation : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public long PurchaseOrderLineId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(PurchaseOrderLineId))] public PurchaseOrderLine? PurchaseOrderLine { get; set; }
    public int CostObjectId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(CostObjectId))] public CostObject? CostObject { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public long Version { get; set; }
}
