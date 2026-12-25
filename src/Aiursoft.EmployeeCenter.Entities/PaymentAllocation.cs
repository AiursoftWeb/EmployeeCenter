using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class PaymentAllocation : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public Guid PaymentId { get; set; }
    [ForeignKey(nameof(PaymentId))] public Payment? Payment { get; set; }
    public int CostObjectId { get; set; }
    [ForeignKey(nameof(CostObjectId))] public CostObject? CostObject { get; set; }
    public decimal Amount { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public long Version { get; set; }
}
