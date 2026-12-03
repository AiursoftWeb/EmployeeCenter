using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class PasswordSummaryDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Account { get; set; }
    public bool HasAttachment { get; set; }
    public string CreatorId { get; set; } = string.Empty;
    public string? CreatorDisplayName { get; set; }
    public string Permission { get; set; } = string.Empty;
    public DateTime? ExpirationDate { get; set; }
    public DateTime CreationTime { get; set; }
}

public sealed class PasswordShareDto
{
    public Guid Id { get; set; }
    public Guid PasswordId { get; set; }
    public string? SharedWithUserId { get; set; }
    public string? SharedWithUserDisplayName { get; set; }
    public string? SharedWithRoleId { get; set; }
    public string? SharedWithRoleName { get; set; }
    public string Permission { get; set; } = string.Empty;
    public DateTime CreationTime { get; set; }
}

public sealed class PasswordDetailDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Account { get; set; }
    public string Secret { get; set; } = string.Empty;
    public string? Note { get; set; }
    public string? FilePath { get; set; }
    public string? DownloadUrl { get; set; }
    public string CreatorId { get; set; } = string.Empty;
    public string? CreatorDisplayName { get; set; }
    public string Permission { get; set; } = string.Empty;
    public bool CanManageShares { get; set; }
    public DateTime? ExpirationDate { get; set; }
    public DateTime CreationTime { get; set; }
}

public sealed class PasswordListResponse : AiurResponse
{
    public List<PasswordSummaryDto> MyPasswords { get; set; } = [];
    public List<PasswordSummaryDto> SharedWithMe { get; set; } = [];
    public List<PasswordSummaryDto> AllPasswords { get; set; } = [];
}

public sealed class PasswordDetailResponse : AiurResponse
{
    public PasswordDetailDto Password { get; set; } = new();
}

public sealed class PasswordShareListResponse : AiurResponse
{
    public Guid PasswordId { get; set; }
    public string PasswordTitle { get; set; } = string.Empty;
    public List<PasswordShareDto> Shares { get; set; } = [];
}

public sealed class PasswordShareDetailResponse : AiurResponse
{
    public PasswordShareDto Share { get; set; } = new();
}

public sealed class CreatePasswordRequest
{
    [Required]
    [MaxLength(100)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? Account { get; set; }

    [Required]
    [MaxLength(100)]
    public string Secret { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string? Note { get; set; }

    [MaxLength(500)]
    public string? FilePath { get; set; }

    public DateTime? ExpirationDate { get; set; }
}

public sealed class UpdatePasswordRequest
{
    [Required]
    [MaxLength(100)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? Account { get; set; }

    [Required]
    [MaxLength(100)]
    public string Secret { get; set; } = string.Empty;

    [MaxLength(1000)]
    public string? Note { get; set; }

    [MaxLength(500)]
    public string? FilePath { get; set; }

    public DateTime? ExpirationDate { get; set; }
}

public sealed class AddPasswordShareRequest
{
    [MaxLength(64)]
    public string? TargetUserId { get; set; }

    [MaxLength(450)]
    public string? TargetRoleId { get; set; }

    public string Permission { get; set; } = "ReadOnly";
}
