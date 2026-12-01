using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class UserSummaryDto
{
    public string Id { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? JobLevel { get; set; }
    public string? Title { get; set; }
    public string? AvatarRelativePath { get; set; }
    public string? AvatarUrl { get; set; }
    public string? ManagerId { get; set; }
    public int? SigningEntityId { get; set; }
    public DateTime? CreationTime { get; set; }
    public List<string> Roles { get; set; } = [];
    // Sensitive fields (populated only when caller has CanEditAndViewDetailsOfUsers or self where permitted)
    public decimal? BaseSalary { get; set; }
    public string? BankName { get; set; }
    public string? BankAccount { get; set; }
    public string? BankAccountName { get; set; }
}

public sealed class BankCardChangeLogDto
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string? OldBankCardNumber { get; set; }
    public string? NewBankCardNumber { get; set; }
    public string? OldBankName { get; set; }
    public string? NewBankName { get; set; }
    public string? OldBankAccountName { get; set; }
    public string? NewBankAccountName { get; set; }
    public DateTime ChangeTime { get; set; }
    public string? ChangedByUserId { get; set; }
    public string? ChangedByDisplayName { get; set; }
}

public sealed class UserDetailDto
{
    public string Id { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? LegalName { get; set; }
    public string? PhoneNumber { get; set; }
    public string? JobLevel { get; set; }
    public string? Title { get; set; }
    public string AvatarRelativePath { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public DateTime CreationTime { get; set; }
    public string? ManagerId { get; set; }
    public string? ManagerDisplayName { get; set; }
    public int? SigningEntityId { get; set; }
    public string? SigningEntityName { get; set; }
    public decimal? BaseSalary { get; set; }
    public string? BankName { get; set; }
    public string? BankAccount { get; set; }
    public string? BankAccountName { get; set; }
    public List<string> Roles { get; set; } = [];
    public List<string> Permissions { get; set; } = [];
    public List<BankCardChangeLogDto> BankCardChangeLogs { get; set; } = [];
}

public sealed class SearchUsersResponse : AiurResponse
{
    public int TotalCount { get; set; }
    public List<UserSummaryDto> Users { get; set; } = [];
}

public sealed class ListUsersResponse : AiurResponse
{
    public List<UserSummaryDto> Users { get; set; } = [];
}

public sealed class UserDetailResponse : AiurResponse
{
    public UserDetailDto User { get; set; } = new();
}

public sealed class CreateUserRequest
{
    [Required]
    [MaxLength(100)]
    public string UserName { get; set; } = string.Empty;

    [Required]
    [MinLength(2)]
    [MaxLength(30)]
    public string DisplayName { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    public string Email { get; set; } = string.Empty;

    [Required]
    [StringLength(100, MinimumLength = 6)]
    public string Password { get; set; } = string.Empty;

    public DateTime? CreationTime { get; set; }

    [MaxLength(100)]
    public string? JobLevel { get; set; }

    [MaxLength(100)]
    public string? Title { get; set; }

    [MaxLength(100)]
    public string? LegalName { get; set; }

    [MaxLength(30)]
    public string? PhoneNumber { get; set; }

    public decimal BaseSalary { get; set; }

    [MaxLength(30)]
    public string? BankAccount { get; set; }

    [MaxLength(30)]
    public string? BankName { get; set; }

    [MaxLength(30)]
    public string? BankAccountName { get; set; }

    [MaxLength(255)]
    public string? ManagerId { get; set; }

    public int? SigningEntityId { get; set; }
}

public sealed class UpdateUserRequest
{
    [Required]
    [MaxLength(100)]
    public string UserName { get; set; } = string.Empty;

    [Required]
    [MinLength(2)]
    [MaxLength(30)]
    public string DisplayName { get; set; } = string.Empty;

    [Required]
    [EmailAddress]
    public string Email { get; set; } = string.Empty;

    [StringLength(100, MinimumLength = 6)]
    public string? Password { get; set; }

    [MaxLength(150)]
    public string? AvatarRelativePath { get; set; }

    public DateTime? CreationTime { get; set; }

    [MaxLength(100)]
    public string? JobLevel { get; set; }

    [MaxLength(100)]
    public string? Title { get; set; }

    [MaxLength(100)]
    public string? LegalName { get; set; }

    [MaxLength(30)]
    public string? PhoneNumber { get; set; }

    public decimal BaseSalary { get; set; }

    [MaxLength(30)]
    public string? BankAccount { get; set; }

    [MaxLength(30)]
    public string? BankName { get; set; }

    [MaxLength(30)]
    public string? BankAccountName { get; set; }

    [MaxLength(255)]
    public string? ManagerId { get; set; }

    public int? SigningEntityId { get; set; }
}

public sealed class UpdateUserRolesRequest
{
    public List<string> Roles { get; set; } = [];
}

public sealed class UpdateMyProfileRequest
{
    [MinLength(2)]
    [MaxLength(30)]
    public string? DisplayName { get; set; }

    [MaxLength(100)]
    public string? LegalName { get; set; }

    [MaxLength(30)]
    public string? PhoneNumber { get; set; }

    [MaxLength(30)]
    public string? BankAccount { get; set; }

    [MaxLength(30)]
    public string? BankName { get; set; }

    [MaxLength(30)]
    public string? BankAccountName { get; set; }

    [MaxLength(150)]
    public string? AvatarRelativePath { get; set; }
}

public sealed class ReportLineResponse : AiurResponse
{
    public UserSummaryDto TargetUser { get; set; } = new();
    public List<UserSummaryDto> ManagerChain { get; set; } = [];
    public List<UserSummaryDto> Subordinates { get; set; } = [];
    public List<UserSummaryDto> Peers { get; set; } = [];
    public string? Warning { get; set; }
}

public sealed class PromotionHistoryDto
{
    public int Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public string? UserDisplayName { get; set; }
    public string? OldJobLevel { get; set; }
    public string? NewJobLevel { get; set; }
    public string? OldTitle { get; set; }
    public string? NewTitle { get; set; }
    public DateTime ChangeTime { get; set; }
    public string? PromoterId { get; set; }
    public string? PromoterDisplayName { get; set; }
}

public sealed class ListPromotionsResponse : AiurResponse
{
    public int TotalPromotionsThisYear { get; set; }
    public int MyPromotionCount { get; set; }
    public bool HasNeverBeenPromoted { get; set; }
    public List<PromotionHistoryDto> Histories { get; set; } = [];
}

public sealed class PromotionResponse : AiurResponse
{
    public PromotionHistoryDto Promotion { get; set; } = new();
}

public sealed class CreatePromotionRequest
{
    [Required]
    [MaxLength(450)]
    public string UserId { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string NewJobLevel { get; set; } = string.Empty;

    [Required]
    [MaxLength(100)]
    public string NewTitle { get; set; } = string.Empty;
}

public sealed class RoleDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int UserCount { get; set; }
    public List<string> Permissions { get; set; } = [];
    public List<UserSummaryDto> Users { get; set; } = [];
}

public sealed class ListRolesResponse : AiurResponse
{
    public List<RoleDto> Roles { get; set; } = [];
}

public sealed class RoleResponse : AiurResponse
{
    public RoleDto Role { get; set; } = new();
}

public sealed class SaveRoleRequest
{
    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    public List<string> Permissions { get; set; } = [];
}

public sealed class PermissionDescriptorDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int RoleCount { get; set; }
    public int UserCount { get; set; }
}

public sealed class ListPermissionsResponse : AiurResponse
{
    public List<PermissionDescriptorDto> Permissions { get; set; } = [];
}
