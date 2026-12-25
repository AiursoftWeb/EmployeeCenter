using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class LegacyAttachmentRegistration
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    [Required, MaxLength(100)] public required string SourceSystem { get; set; }
    [Required, MaxLength(100)] public required string SourceType { get; set; }
    [Required, MaxLength(100)] public required string LegacyId { get; set; }
    [Required, MaxLength(100)] public required string SourceField { get; set; }
    [Required, MaxLength(64)] public required string SourcePathHash { get; set; }
    [Required, MaxLength(64)] public required string FileSha256 { get; set; }
    public long FileSize { get; set; }
    public Guid AttachmentId { get; set; }
    [ForeignKey(nameof(AttachmentId))] public Attachment? Attachment { get; set; }
    public DateTime CreationTime { get; init; } = DateTime.UtcNow;
}
