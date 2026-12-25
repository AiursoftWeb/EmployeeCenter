using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class PaymentSettlement : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public Guid PaymentId { get; set; }
    [ForeignKey(nameof(PaymentId))] public Payment? Payment { get; set; }
    public Guid PayableId { get; set; }
    [ForeignKey(nameof(PayableId))] public Payable? Payable { get; set; }
    public decimal Amount { get; set; }
    public PaymentSettlementStatus Status { get; set; } = PaymentSettlementStatus.Proposed;
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime? SettledAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public long Version { get; set; }
}
