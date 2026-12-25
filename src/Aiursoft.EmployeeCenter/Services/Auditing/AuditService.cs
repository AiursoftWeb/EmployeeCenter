using System.Text.Json;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.EmployeeCenter.Services.Auditing;

public class AuditService(EmployeeCenterDbContext dbContext) : IScopedDependency
{
    public AuditEntry Append(
        string targetType,
        string targetId,
        string action,
        User? actor,
        object? before = null,
        object? after = null,
        object? metadata = null,
        string? correlationId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetType);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);

        var entry = new AuditEntry
        {
            TargetType = targetType,
            TargetId = targetId,
            Action = action,
            ActorId = actor?.Id,
            ActorDisplayName = actor?.DisplayName,
            CorrelationId = correlationId,
            BeforeJson = Serialize(before),
            AfterJson = Serialize(after),
            MetadataJson = Serialize(metadata)
        };
        dbContext.AuditEntries.Add(entry);
        return entry;
    }

    private static string? Serialize(object? value) =>
        value == null ? null : JsonSerializer.Serialize(value);
}
