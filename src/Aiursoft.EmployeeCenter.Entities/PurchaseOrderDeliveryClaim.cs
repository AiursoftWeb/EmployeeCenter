using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

/// <summary>
/// The reusable authoritative claim for a purchase order line. A null release time means the line is held.
/// Releasing retains the prior holder and release audit fields while allowing the same row to be claimed again.
/// </summary>
public class PurchaseOrderDeliveryClaim : IConcurrencyVersioned
{
    [Key] public long PurchaseOrderLineId { get; set; }
    [ForeignKey(nameof(PurchaseOrderLineId))] public PurchaseOrderLine? PurchaseOrderLine { get; set; }
    public Guid HeldDeliveryAcceptanceId { get; set; }
    [ForeignKey(nameof(HeldDeliveryAcceptanceId))] public DeliveryAcceptance? HeldDeliveryAcceptance { get; set; }
    [Required, MaxLength(255)] public required string ClaimedById { get; set; }
    [MaxLength(100)] public string? ClaimedByDisplayName { get; set; }
    public DateTime ClaimedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ReleasedAt { get; set; }
    [MaxLength(255)] public string? ReleasedById { get; set; }
    [MaxLength(100)] public string? ReleasedByDisplayName { get; set; }
    [MaxLength(100)] public string? ReleaseReason { get; set; }
    public long Version { get; set; }
}
