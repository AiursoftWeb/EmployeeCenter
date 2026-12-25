using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Services.LegacyMigration;

public sealed record LegacyReimbursementOptions(
    int CostObjectId,
    IReadOnlyDictionary<string, string> CategoryMappings,
    string? ExplicitFallbackCategory,
    string MappingVersion,
    IReadOnlyList<string> ApprovedAttachmentRoots);

public sealed record LegacyCollectionMapping(
    int LegacyRecordId,
    Guid SalesInvoiceId,
    int CustomerId,
    int ProjectId,
    int CompanyEntityId,
    int FinanceAccountId,
    int CurrencyExponent);

public sealed record LegacyCollectionOptions(
    IReadOnlyDictionary<int, LegacyCollectionMapping> RecordMappings,
    string MappingVersion,
    IReadOnlyList<string> ApprovedAttachmentRoots);

public sealed record LegacyMigrationRunRequest(
    LegacyMigrationSourceKind SourceKind,
    LegacyMigrationMode Mode,
    int BatchSize,
    int? Cursor,
    IReadOnlyList<int>? LegacyIds,
    LegacyReimbursementOptions? Reimbursement,
    LegacyCollectionOptions? Collection,
    bool RetryChangedSource = false,
    Guid? EvidenceBatchId = null);

public sealed record LegacyMigrationItemResult(
    string LegacyId,
    LegacyMigrationOutcome Outcome,
    string? TargetType,
    string? TargetId,
    IReadOnlyList<string> Warnings,
    string? ErrorCode,
    string? Detail);

public sealed record LegacyMigrationRunResult(Guid BatchId, IReadOnlyList<LegacyMigrationItemResult> Items);

public sealed record LegacyAttachmentCandidate(
    string SourceSystem,
    string SourceType,
    string LegacyId,
    string SourceField,
    string LegacyPath,
    AttachmentOwnerType OwnerType,
    string OwnerId,
    AttachmentCategory Category);

public sealed record LegacyAttachmentResult(
    bool Success,
    bool Skipped,
    Guid? AttachmentId,
    string? Sha256,
    long? Size,
    string? ErrorCode,
    string? Detail,
    string? SourceField = null,
    string? NewlyCreatedStoragePath = null,
    string? SourcePathHash = null,
    string? ApprovedRootHash = null);

public sealed record LegacyReconciliationBucket(string Status, string Currency, int Count, decimal Total);

public sealed record LegacyReconciliationReport(
    Guid BatchId,
    LegacyMigrationSourceKind SourceKind,
    IReadOnlyList<LegacyReconciliationBucket> Source,
    IReadOnlyList<LegacyReconciliationBucket> Target,
    int Succeeded,
    int Skipped,
    int Failed,
    int Warnings,
    int MissingAttachments,
    int UnresolvedReferences,
    IReadOnlyList<string> InvariantErrors,
    DateTime GeneratedAt);
