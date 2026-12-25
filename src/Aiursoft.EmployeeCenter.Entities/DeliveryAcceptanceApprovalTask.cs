using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class DeliveryAcceptanceApprovalTask : IConcurrencyVersioned
{
    [Key] public long Id { get; init; }
    public Guid DeliveryAcceptanceId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(DeliveryAcceptanceId))] public DeliveryAcceptance? DeliveryAcceptance { get; set; }
    public int Attempt { get; set; } = 1;
    public DeliveryAcceptanceApprovalStepType StepType { get; set; }
    public int Sequence { get; set; }
    public int? ProjectId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(ProjectId))] public Project? Project { get; set; }
    [MaxLength(255)] public string? AssigneeUserId { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(AssigneeUserId))] public User? AssigneeUser { get; set; }
    [MaxLength(100)] public string? AssigneeDisplayName { get; set; }
    [MaxLength(100)] public string? RequiredPermission { get; set; }
    public DeliveryAcceptanceApprovalTaskStatus Status { get; set; } = DeliveryAcceptanceApprovalTaskStatus.Waiting;
    [MaxLength(255)] public string? ActedById { get; set; }
    [Newtonsoft.Json.JsonIgnore, ForeignKey(nameof(ActedById))] public User? ActedBy { get; set; }
    [MaxLength(100)] public string? ActedByDisplayName { get; set; }
    [MaxLength(500)] public string? Comment { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime? ActedAt { get; set; }
    public long Version { get; set; }
}
