using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.LegacyMigration;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.LegacyFinanceMigrationViewModels;

public class IndexViewModel : UiStackLayoutViewModel
{
    public IndexViewModel() => PageTitle = "Legacy Finance Migration";
    public IReadOnlyList<LegacyMigrationBatch> Batches { get; set; } = [];
    public bool MigrationEnabled { get; set; }
    public bool ReimbursementWritesEnabled { get; set; }
    public bool CollectionWritesEnabled { get; set; }
}

public class DetailsViewModel : UiStackLayoutViewModel
{
    public DetailsViewModel() => PageTitle = "Migration Batch";
    public required LegacyMigrationBatch Batch { get; set; }
    public IReadOnlyList<LegacyMigrationRecord> Records { get; set; } = [];
}

public class FailuresViewModel : UiStackLayoutViewModel
{
    public FailuresViewModel() => PageTitle = "Migration Failures";
    public required LegacyMigrationBatch Batch { get; set; }
    public IReadOnlyList<LegacyMigrationFailure> Failures { get; set; } = [];
}

public class ReconciliationViewModel : UiStackLayoutViewModel
{
    public ReconciliationViewModel() => PageTitle = "Migration Reconciliation";
    public required LegacyReconciliationReport Report { get; set; }
}

public class ReimbursementRunViewModel
{
    [Range(1, 500)] public int BatchSize { get; set; } = 100;
    public int? Cursor { get; set; }
    public string? LegacyIds { get; set; }
    [Range(1, int.MaxValue)] public int CostObjectId { get; set; }
    [Required, MaxLength(100)] public string MappingVersion { get; set; } = "p7-v1";
    [Required] public string CategoryMappingsJson { get; set; } = "{}";
    [MaxLength(50)] public string? ExplicitFallbackCategory { get; set; }
    public string? ApprovedAttachmentRoots { get; set; }
    public Guid? EvidenceBatchId { get; set; }
}

public class CollectionRunViewModel
{
    [Range(1, 500)] public int BatchSize { get; set; } = 100;
    public int? Cursor { get; set; }
    public string? LegacyIds { get; set; }
    [Required, MaxLength(100)] public string MappingVersion { get; set; } = "p7-v1";
    [Required] public string RecordMappingsJson { get; set; } = "{}";
    public string? ApprovedAttachmentRoots { get; set; }
    public Guid? EvidenceBatchId { get; set; }
}

public class FinalizeViewModel
{
    [Required] public LegacyMigrationSourceKind SourceKind { get; set; }
    [Required, RegularExpression("FINALIZE-READ-ONLY")] public string Confirmation { get; set; } = string.Empty;
}
