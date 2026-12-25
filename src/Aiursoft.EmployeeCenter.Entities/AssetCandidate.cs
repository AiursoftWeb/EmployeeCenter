using System.ComponentModel.DataAnnotations;

namespace Aiursoft.EmployeeCenter.Entities;

public class AssetCandidate
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid DeliveryAcceptanceId { get; init; }
    [Required, MaxLength(30)] public required string AcceptanceNo { get; init; }
    public Guid PurchaseOrderId { get; init; }
    [Required, MaxLength(30)] public required string PurchaseOrderNo { get; init; }
    public long PurchaseOrderLineId { get; init; }
    public int PurchaseOrderLineSequence { get; init; }
    [Required, MaxLength(500)] public required string Description { get; init; }
    [MaxLength(100)] public string? Specification { get; init; }
    [Required, MaxLength(200)] public required string BuyerCompanyName { get; init; }
    [Required, MaxLength(200)] public required string SupplierName { get; init; }
    [Required, MaxLength(10)] public required string Currency { get; init; }
    public decimal AcceptedAmount { get; init; }
    public decimal? AcceptedQuantity { get; init; }
    public DateTime AcceptedAt { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public AssetCandidateStatus Status { get; set; } = AssetCandidateStatus.Pending;
    [MaxLength(2000)] public string? ResolutionReason { get; set; }
    [MaxLength(255)] public string? ResolvedById { get; set; }
    [MaxLength(100)] public string? ResolvedByDisplayName { get; set; }
    public DateTime? ResolvedAt { get; set; }
}
