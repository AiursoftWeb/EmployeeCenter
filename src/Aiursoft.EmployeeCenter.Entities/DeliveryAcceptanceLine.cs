using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class DeliveryAcceptanceLine
{
    [Key] public long Id { get; init; }
    public Guid DeliveryAcceptanceId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(DeliveryAcceptanceId))] public DeliveryAcceptance? DeliveryAcceptance { get; set; }
    public long PurchaseOrderLineId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(PurchaseOrderLineId))] public PurchaseOrderLine? PurchaseOrderLine { get; set; }
    // Retained for historic, money-based acceptances. New batches use ReceivedQuantity.
    public decimal AcceptedAmount { get; set; }
    public decimal ReceivedQuantity { get; set; }
}
