using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class BlueprintFolderDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? ParentFolderId { get; set; }
    public DateTime CreateTime { get; set; }
}

public sealed class BlueprintSummaryDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public int? FolderId { get; set; }
    public string? FolderName { get; set; }
    public string AuthorId { get; set; } = string.Empty;
    public string? AuthorDisplayName { get; set; }
    public DateTime CreationTime { get; set; }
    public DateTime UpdateTime { get; set; }
}

public sealed class BlueprintDetailDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public int? FolderId { get; set; }
    public string? FolderName { get; set; }
    public string AuthorId { get; set; } = string.Empty;
    public string? AuthorDisplayName { get; set; }
    public DateTime CreationTime { get; set; }
    public DateTime UpdateTime { get; set; }
}

public sealed class BlueprintListResponse : AiurResponse
{
    public BlueprintFolderDto? CurrentFolder { get; set; }
    public List<BlueprintFolderDto> SubFolders { get; set; } = [];
    public List<BlueprintSummaryDto> Blueprints { get; set; } = [];
}

public sealed class BlueprintDetailResponse : AiurResponse
{
    public BlueprintDetailDto Blueprint { get; set; } = new();
}

public sealed class BlueprintFolderListResponse : AiurResponse
{
    public List<BlueprintFolderDto> Folders { get; set; } = [];
}

public sealed class BlueprintFolderDetailResponse : AiurResponse
{
    public BlueprintFolderDto Folder { get; set; } = new();
}

public sealed class SaveBlueprintRequest
{
    [Required]
    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    [Required]
    public string Content { get; set; } = string.Empty;

    public int? FolderId { get; set; }
}

public sealed class SaveBlueprintFolderRequest
{
    [Required]
    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    public int? ParentFolderId { get; set; }
}

public sealed class RequirementSummaryDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string SubmitterId { get; set; } = string.Empty;
    public string? SubmitterDisplayName { get; set; }
    public DateTime CreationTime { get; set; }
    public DateTime UpdateTime { get; set; }
}

public sealed class RequirementCommentDto
{
    public int Id { get; set; }
    public int RequirementId { get; set; }
    public int? ParentCommentId { get; set; }
    public string AuthorId { get; set; } = string.Empty;
    public string? AuthorDisplayName { get; set; }
    public string Content { get; set; } = string.Empty;
    public DateTime CreateTime { get; set; }
    public List<RequirementCommentDto> Replies { get; set; } = [];
}

public sealed class RequirementDetailDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string SubmitterId { get; set; } = string.Empty;
    public string? SubmitterDisplayName { get; set; }
    public DateTime CreationTime { get; set; }
    public DateTime UpdateTime { get; set; }
    public List<RequirementCommentDto> Comments { get; set; } = [];
}

public sealed class RequirementListResponse : AiurResponse
{
    public List<RequirementSummaryDto> Requirements { get; set; } = [];
}

public sealed class RequirementDetailResponse : AiurResponse
{
    public RequirementDetailDto Requirement { get; set; } = new();
}

public sealed class RequirementCommentResponse : AiurResponse
{
    public RequirementCommentDto Comment { get; set; } = new();
}

public sealed class SaveRequirementRequest
{
    [Required]
    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    [Required]
    public string Content { get; set; } = string.Empty;
}

public sealed class AddRequirementCommentRequest
{
    [Required]
    public string Content { get; set; } = string.Empty;

    public int? ReplyToId { get; set; }
}
