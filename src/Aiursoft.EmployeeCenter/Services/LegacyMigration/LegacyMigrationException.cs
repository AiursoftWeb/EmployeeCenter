namespace Aiursoft.EmployeeCenter.Services.LegacyMigration;

public sealed class LegacyMigrationLeaseLostException() : OperationCanceledException(
    "The migration execution lease was revoked; no further aggregate work may be committed.");

public sealed class LegacyMigrationException(
    string code,
    string detail,
    bool retryable = false,
    Exception? innerException = null) : Exception(detail, innerException)
{
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
}
