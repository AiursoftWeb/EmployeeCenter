using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class LegacyCutoverMarker : IConcurrencyVersioned
{
    [Key] public LegacyMigrationSourceKind SourceKind { get; init; }
    public LegacyCutoverStatus Status { get; set; } = LegacyCutoverStatus.Finalized;
    public DateTime FinalizedAt { get; set; }
    [Required, MaxLength(255)] public required string FinalizedById { get; set; }
    [ForeignKey(nameof(FinalizedById))] public User? FinalizedBy { get; set; }
    [Required, MaxLength(100)] public required string FinalizedByDisplayName { get; set; }
    [Required, MaxLength(100)] public required string FinalizationVersion { get; set; }
    public long Version { get; set; }
}
