using System.ComponentModel.DataAnnotations;

namespace Aiursoft.EmployeeCenter.Entities;

public class AuditEntry
{
    [Key]
    public long Id { get; init; }

    [Required]
    [MaxLength(100)]
    public required string TargetType { get; init; }

    [Required]
    [MaxLength(100)]
    public required string TargetId { get; init; }

    [Required]
    [MaxLength(100)]
    public required string Action { get; init; }

    [MaxLength(255)]
    public string? ActorId { get; init; }

    [MaxLength(100)]
    public string? ActorDisplayName { get; init; }

    [MaxLength(100)]
    public string? CorrelationId { get; init; }

    public string? BeforeJson { get; init; }

    public string? AfterJson { get; init; }

    public string? MetadataJson { get; init; }

    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}
