using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public class Attachment : IConcurrencyVersioned
{
    [Key]
    public Guid Id { get; init; } = Guid.NewGuid();

    public AttachmentStorageArea StorageArea { get; set; } = AttachmentStorageArea.Vault;

    [Required]
    [MaxLength(500)]
    public required string StoragePath { get; set; }

    [Required]
    [MaxLength(255)]
    public required string OriginalFileName { get; set; }

    [Required]
    [MaxLength(255)]
    public string ContentType { get; set; } = "application/octet-stream";

    public long Size { get; set; }

    [Required]
    [MaxLength(64)]
    public required string Sha256 { get; set; }

    public AttachmentScanStatus ScanStatus { get; set; } = AttachmentScanStatus.NotScanned;

    [MaxLength(255)]
    public string? UploadedById { get; set; }

    [ForeignKey(nameof(UploadedById))]
    public User? UploadedBy { get; set; }

    [MaxLength(100)]
    public string? UploadedByDisplayName { get; set; }

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

    public DateTime? DeletedAt { get; set; }

    public long Version { get; set; }

    public ICollection<AttachmentLink> Links { get; init; } = new List<AttachmentLink>();
}
