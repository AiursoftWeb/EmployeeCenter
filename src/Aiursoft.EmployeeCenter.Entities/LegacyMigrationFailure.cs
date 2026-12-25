using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class LegacyMigrationFailure
{
    [Key] public long Id { get; init; }
    public Guid BatchId { get; set; }
    [ForeignKey(nameof(BatchId))] public LegacyMigrationBatch? Batch { get; set; }
    public Guid? RecordId { get; set; }
    [ForeignKey(nameof(RecordId))] public LegacyMigrationRecord? Record { get; set; }
    [Required, MaxLength(100)] public required string SourceSystem { get; set; }
    [Required, MaxLength(100)] public required string SourceType { get; set; }
    [Required, MaxLength(100)] public required string LegacyId { get; set; }
    public LegacyMigrationStage Stage { get; set; }
    [Required, MaxLength(100)] public required string ErrorCode { get; set; }
    [Required, MaxLength(2000)] public required string SanitizedDetail { get; set; }
    public bool Retryable { get; set; }
    public Guid? SupersededByRecordId { get; set; }
    [ForeignKey(nameof(SupersededByRecordId))] public LegacyMigrationRecord? SupersededByRecord { get; set; }
    public DateTime? ResolvedAt { get; set; }
    [MaxLength(255)] public string? ResolvedById { get; set; }
    [ForeignKey(nameof(ResolvedById))] public User? ResolvedBy { get; set; }
    [MaxLength(500)] public string? ResolutionReason { get; set; }
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
}
