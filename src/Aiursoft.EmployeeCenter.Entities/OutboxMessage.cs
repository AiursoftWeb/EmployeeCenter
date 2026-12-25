using System.ComponentModel.DataAnnotations;

namespace Aiursoft.EmployeeCenter.Entities;

public class OutboxMessage : IConcurrencyVersioned
{
    [Key]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required]
    [MaxLength(200)]
    public required string Type { get; init; }

    [Required]
    public required string PayloadJson { get; init; }

    [MaxLength(100)]
    public string? CorrelationId { get; init; }

    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;

    public DateTime? ProcessedAt { get; set; }

    public int AttemptCount { get; set; }

    public DateTime? NextAttemptAt { get; set; }

    [MaxLength(1000)]
    public string? LastError { get; set; }

    public long Version { get; set; }
}
