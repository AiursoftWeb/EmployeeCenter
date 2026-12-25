namespace Aiursoft.EmployeeCenter.Entities;

public enum LegacyMigrationSourceKind
{
    Reimbursement,
    CollectionRecord
}

public enum LegacyMigrationMode
{
    DryRun,
    Apply
}

public enum LegacyMigrationBatchStatus
{
    Created,
    Running,
    Completed,
    CompletedWithFailures,
    Failed,
    Finalized,
    Abandoned
}

public enum LegacyCutoverStatus
{
    Finalized
}

public enum LegacyMigrationOutcome
{
    Succeeded,
    Skipped,
    Failed,
    Conflict
}

public enum LegacyMigrationStage
{
    Validation,
    Mapping,
    Fingerprint,
    Attachment,
    Persistence,
    Reconciliation,
    Cutover
}
