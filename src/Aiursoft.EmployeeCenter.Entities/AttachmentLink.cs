using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class AttachmentLink
{
    [Key]
    public long Id { get; init; }

    public Guid AttachmentId { get; set; }

    [ForeignKey(nameof(AttachmentId))]
    public Attachment? Attachment { get; set; }

    public AttachmentOwnerType OwnerType { get; set; }

    [Required]
    [MaxLength(100)]
    public required string OwnerId { get; set; }

    public AttachmentCategory Category { get; set; } = AttachmentCategory.General;

    [MaxLength(255)]
    public string? CreatedById { get; set; }

    [ForeignKey(nameof(CreatedById))]
    public User? CreatedBy { get; set; }

    [MaxLength(100)]
    public string? CreatedByDisplayName { get; set; }

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

    public DateTime? RemovedAt { get; set; }
}
