using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Models.DocumentViewModels;

public class RegisterAttachmentRequest
{
    [Required]
    [MaxLength(500)]
    public string StoragePath { get; set; } = string.Empty;

    [Required]
    [MaxLength(255)]
    public string OriginalFileName { get; set; } = string.Empty;

    [MaxLength(255)]
    public string? ContentType { get; set; }
}

public class LinkAttachmentRequest
{
    [Required]
    public AttachmentOwnerType OwnerType { get; set; }

    [Required]
    [MaxLength(100)]
    public string OwnerId { get; set; } = string.Empty;

    [Required]
    public AttachmentCategory Category { get; set; } = AttachmentCategory.General;
}
