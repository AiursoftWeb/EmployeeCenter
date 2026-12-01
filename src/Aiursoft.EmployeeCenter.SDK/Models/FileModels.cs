using System.ComponentModel.DataAnnotations;
using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.EmployeeCenter.SDK.Models;

public sealed class FileUploadGrantRequest
{
    [Required]
    [MaxLength(64)]
    public string Purpose { get; set; } = string.Empty;
}

public sealed class FileUploadGrantResponse : AiurResponse
{
    public string Purpose { get; set; } = string.Empty;
    public string UploadUrl { get; set; } = string.Empty;
    public string Subfolder { get; set; } = string.Empty;
    public bool IsVault { get; set; }
    public int MaxSizeInMb { get; set; }
    public List<string> AllowedExtensions { get; set; } = [];
}

public sealed class UploadedFileResult
{
    public string Path { get; set; } = string.Empty;
    public string InternetPath { get; set; } = string.Empty;
}
