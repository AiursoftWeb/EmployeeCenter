using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class LegacyMigrationRecord : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid BatchId { get; set; }
    [ForeignKey(nameof(BatchId))] public LegacyMigrationBatch? Batch { get; set; }
    [Required, MaxLength(100)] public required string SourceSystem { get; set; }
    [Required, MaxLength(100)] public required string SourceType { get; set; }
    [Required, MaxLength(100)] public required string LegacyId { get; set; }
    [MaxLength(100)] public string? TargetType { get; set; }
    [MaxLength(100)] public string? TargetId { get; set; }
    [Required, MaxLength(64)] public required string SourceFingerprint { get; set; }
    [Required, MaxLength(100)] public required string MappingVersion { get; set; }
    [Required, MaxLength(64)] public required string ConfigHash { get; set; }
    [MaxLength(350)] public string? SuccessfulIdentity { get; set; }
    public LegacyMigrationMode Mode { get; set; }
    public LegacyMigrationOutcome Outcome { get; set; }
    [MaxLength(4000)] public string? AttachmentEvidenceJson { get; set; }
    [MaxLength(2000)] public string? WarningSummary { get; set; }
    [MaxLength(2000)] public string? ErrorSummary { get; set; }
    public Guid? SupersededByRecordId { get; set; }
    [ForeignKey(nameof(SupersededByRecordId))] public LegacyMigrationRecord? SupersededByRecord { get; set; }
    public DateTime? ResolvedAt { get; set; }
    [MaxLength(255)] public string? ResolvedById { get; set; }
    [ForeignKey(nameof(ResolvedById))] public User? ResolvedBy { get; set; }
    [MaxLength(500)] public string? ResolutionReason { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public long Version { get; set; }
    public ICollection<LegacyMigrationFailure> Failures { get; init; } = new List<LegacyMigrationFailure>();
}
