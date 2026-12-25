using System.ComponentModel.DataAnnotations;

namespace Aiursoft.EmployeeCenter.Entities;

public class IdempotencyRecord : IConcurrencyVersioned
{
    [Key]
    public long Id { get; init; }

    [Required]
    [MaxLength(100)]
    public required string Scope { get; init; }

    [Required]
    [MaxLength(100)]
    public required string Key { get; init; }

    [MaxLength(255)]
    public string? ActorId { get; init; }

    [Required]
    [MaxLength(64)]
    public required string RequestHash { get; init; }

    public IdempotencyStatus Status { get; set; } = IdempotencyStatus.Processing;

    public Guid LeaseToken { get; init; } = Guid.NewGuid();

    public string? ResponseJson { get; set; }

    [MaxLength(1000)]
    public string? Error { get; set; }

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

    public DateTime? CompletedAt { get; set; }

    public DateTime ExpiresAt { get; init; }

    public long Version { get; set; }
}
