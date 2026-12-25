using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class Payable : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid DeliveryAcceptanceId { get; set; }
    [ForeignKey(nameof(DeliveryAcceptanceId))] public DeliveryAcceptance? DeliveryAcceptance { get; set; }
    public int BuyerCompanyEntityId { get; set; }
    [ForeignKey(nameof(BuyerCompanyEntityId))] public CompanyEntity? BuyerCompanyEntity { get; set; }
    public int SupplierId { get; set; }
    [ForeignKey(nameof(SupplierId))] public Supplier? Supplier { get; set; }
    [Required, MaxLength(10)] public required string Currency { get; set; }
    public decimal OriginalAmount { get; set; }
    public decimal SettledAmount { get; set; }
    public DateTime DueDate { get; set; }
    public PayableStatus Status { get; set; } = PayableStatus.Open;
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public long Version { get; set; }
    public ICollection<PaymentSettlement> Settlements { get; init; } = new List<PaymentSettlement>();
}
