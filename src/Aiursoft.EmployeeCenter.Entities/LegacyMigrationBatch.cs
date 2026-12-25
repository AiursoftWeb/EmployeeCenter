using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class LegacyMigrationBatch : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public LegacyMigrationSourceKind SourceKind { get; set; }
    public LegacyMigrationMode Mode { get; set; }
    public LegacyMigrationBatchStatus Status { get; set; } = LegacyMigrationBatchStatus.Created;
    public Guid? ExecutionLease { get; set; }
    public DateTime? LeaseRevokedAt { get; set; }
    [MaxLength(255)] public string? LeaseRevokedById { get; set; }
    [ForeignKey(nameof(LeaseRevokedById))] public User? LeaseRevokedBy { get; set; }
    [MaxLength(100)] public string? LeaseRevokedByDisplayName { get; set; }
    [MaxLength(500)] public string? TerminalReason { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    [MaxLength(100)] public string? Cursor { get; set; }
    public int ProcessedCount { get; set; }
    public int SucceededCount { get; set; }
    public int SkippedCount { get; set; }
    public int FailedCount { get; set; }
    public int WarningCount { get; set; }
    [Required, MaxLength(255)] public required string OperatorId { get; set; }
    [ForeignKey(nameof(OperatorId))] public User? Operator { get; set; }
    [Required, MaxLength(100)] public required string OperatorDisplayName { get; set; }
    [Required, MaxLength(100)] public required string MappingVersion { get; set; }
    [Required, MaxLength(64)] public required string ConfigHash { get; set; }
    [Required, MaxLength(64)] public required string EvidenceConfigHash { get; set; }
    [Required] public required string SafeConfigSummaryJson { get; set; }
    public string? ReconciliationJson { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime UpdateTime { get; set; } = DateTime.UtcNow;
    public long Version { get; set; }
    public ICollection<LegacyMigrationRecord> Records { get; init; } = new List<LegacyMigrationRecord>();
    public ICollection<LegacyMigrationFailure> Failures { get; init; } = new List<LegacyMigrationFailure>();
}
