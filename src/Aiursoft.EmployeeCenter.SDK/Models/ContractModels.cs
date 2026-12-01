using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class ContractFolderDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? ParentFolderId { get; set; }
    public DateTime CreateTime { get; set; }
    public int SubFolderCount { get; set; }
    public int ContractCount { get; set; }
}

public sealed class ContractOcrResultDto
{
    public int Id { get; set; }
    public int ContractId { get; set; }
    public string? JsonResult { get; set; }
    public string? PlainText { get; set; }
    public DateTime CreateTime { get; set; }
}

public sealed class ContractDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string? DownloadUrl { get; set; }
    public string HistoryKey { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool IsPublic { get; set; }
    public int? FolderId { get; set; }
    public string? FolderName { get; set; }
    public DateTime CreateTime { get; set; }
    public int OcrAttemptCount { get; set; }
    public int EmptyResultCount { get; set; }
    public DateTime? LastOcrAttemptTime { get; set; }
    public ContractOcrResultDto? OcrResult { get; set; }
}

public sealed class ContractChangeLogDto
{
    public Guid Id { get; set; }
    public string? ContractKey { get; set; }
    public string ContractName { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class ListContractsResponse : AiurResponse
{
    public int? CurrentFolderId { get; set; }
    public string? CurrentFolderName { get; set; }
    public List<ContractFolderDto> SubFolders { get; set; } = [];
    public List<ContractDto> Contracts { get; set; } = [];
}

public sealed class ContractResponse : AiurResponse
{
    public ContractDto Contract { get; set; } = new();
}

public sealed class ContractOcrResponse : AiurResponse
{
    public int ContractId { get; set; }
    public int OcrAttemptCount { get; set; }
    public int EmptyResultCount { get; set; }
    public DateTime? LastOcrAttemptTime { get; set; }
    public ContractOcrResultDto? Result { get; set; }
}

public sealed class ContractHistoryResponse : AiurResponse
{
    public List<ContractChangeLogDto> Logs { get; set; } = [];
}

public sealed class ListContractFoldersResponse : AiurResponse
{
    public List<ContractFolderDto> Folders { get; set; } = [];
}

public sealed class ContractFolderResponse : AiurResponse
{
    public ContractFolderDto Folder { get; set; } = new();
}

public sealed class SaveContractRequest
{
    [Required]
    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(200)]
    public string FilePath { get; set; } = string.Empty;

    [Required]
    [MaxLength(32)]
    public string Status { get; set; } = "Active";

    public bool IsPublic { get; set; }

    public int? FolderId { get; set; }
}

public sealed class MoveContractRequest
{
    public int? FolderId { get; set; }
}

public sealed class SaveContractFolderRequest
{
    [Required]
    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    public int? ParentFolderId { get; set; }
}
