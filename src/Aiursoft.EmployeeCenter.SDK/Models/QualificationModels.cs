using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class BusinessQualificationDto
{
    public int Id { get; set; }
    public int CompanyEntityId { get; set; }
    public string? CompanyName { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string OriginalSha256 { get; set; } = string.Empty;
    public string CreatedById { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public bool IsActive { get; set; }
}

public sealed class QualificationLinkIssueDto
{
    public Guid Id { get; set; }
    public string IssuedToId { get; set; } = string.Empty;
    public string IssuedToName { get; set; } = string.Empty;
    public DateTime IssuedAt { get; set; }
}

public sealed class QualificationDownloadDto
{
    public Guid Id { get; set; }
    public int BusinessQualificationId { get; set; }
    public string QualificationName { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string ApplicantId { get; set; } = string.Empty;
    public string ApplicantName { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public string Recipient { get; set; } = string.Empty;
    public string OriginalSha256 { get; set; } = string.Empty;
    public string GeneratedSha256 { get; set; } = string.Empty;
    public string? ArchiveSha256 { get; set; }
    public int LinkIssuedCount { get; set; }
    public DateTime? LastLinkIssuedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool QualificationIsActive { get; set; }
}

public sealed class QualificationListResponse : AiurResponse
{
    public List<BusinessQualificationDto> Qualifications { get; set; } = [];
}

public sealed class QualificationDetailResponse : AiurResponse
{
    public BusinessQualificationDto Qualification { get; set; } = new();
}

public sealed class QualificationDownloadListResponse : AiurResponse
{
    public int Page { get; set; }
    public bool HasNextPage { get; set; }
    public List<QualificationDownloadDto> Records { get; set; } = [];
}

public sealed class QualificationDownloadDetailResponse : AiurResponse
{
    public QualificationDownloadDto Record { get; set; } = new();
    public List<QualificationLinkIssueDto> LinkIssues { get; set; } = [];
}

public sealed class QualificationDownloadLinkResponse : AiurResponse
{
    public Guid RecordId { get; set; }
    public string DownloadUrl { get; set; } = string.Empty;
    public int ExpiresInMinutes { get; set; } = 60;
}

public sealed class QualificationDetectResponse : AiurResponse
{
    public bool Detected { get; set; }
    public Guid? TraceId { get; set; }
    public QualificationDownloadDto? MatchedRecord { get; set; }
}

public sealed class CreateQualificationRequest
{
    public int CompanyEntityId { get; set; }

    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(50)]
    public string Version { get; set; } = string.Empty;

    [Required]
    [MaxLength(500)]
    public string OriginalPath { get; set; } = string.Empty;
}

public sealed class ApplyQualificationRequest
{
    public int QualificationId { get; set; }

    [Required]
    [MaxLength(120)]
    public string Purpose { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string Recipient { get; set; } = string.Empty;

    [MaxLength(16)]
    public string WatermarkLanguage { get; set; } = "auto";
}

public sealed class DetectQualificationRequest
{
    [Required]
    [MaxLength(500)]
    public string ImagePath { get; set; } = string.Empty;
}
