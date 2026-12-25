using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class DocumentProcessingJob : IConcurrencyVersioned
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public Guid InvoiceDocumentId { get; set; }
    [ForeignKey(nameof(InvoiceDocumentId))] public InvoiceDocument? InvoiceDocument { get; set; }
    public DocumentProcessingJobStatus Status { get; set; } = DocumentProcessingJobStatus.Pending;
    public int AttemptCount { get; set; }
    public int MaxAttempts { get; set; } = 5;
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
    public Guid? LeaseToken { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
    [MaxLength(1000)] public string? LastError { get; set; }
    [MaxLength(100)] public string? ProcessorVersion { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public long Version { get; set; }
}
